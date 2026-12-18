using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Drives the real browser: opens pages, uses the keyboard, freezes and frees tabs, measures memory
/// and takes screenshots. Run with: Vireo.exe --selftest OUTDIR BASEURL
/// </summary>
internal sealed partial class SelfTest(MainWindow w, string outDir, string baseUrl)
{
    private readonly List<object> _results = [];
    private bool _failed;

    public static bool TryParse(string[] args, out string outDir, out string baseUrl)
    {
        var i = Array.IndexOf(args, "--selftest");
        outDir = i >= 0 && args.Length > i + 1 ? args[i + 1] : "";
        baseUrl = i >= 0 && args.Length > i + 2 ? args[i + 2] : "";
        return i >= 0 && outDir.Length > 0 && baseUrl.Length > 0;
    }

    private void Check(string name, bool ok, string? detail = "")
    {
        detail ??= "";
        // Its keys were not pressed (another program holds them, or Vireo was not in front): not a result either way.
        if (_keysWithheld is { } why) { _keysWithheld = null; Console.WriteLine($"SKIP  {name}  ({why})"); return; }
        _results.Add(new { name, ok, detail });
        if (!ok) _failed = true;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int timeoutMs = 15000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    private async Task Shot(string name, MainWindow? of = null)
    {
        await Task.Delay(500); // let animations settle
        try
        {
            // Only Vireo's own windows are drawn into the picture: nothing else on the screen is ever captured.
            using var bmp = Native.CaptureOwnWindows((of ?? w).Handle);
            Directory.CreateDirectory(outDir);
            bmp.Save(Path.Combine(outDir, name + ".png"), ImageFormat.Png);
        }
        catch (Exception e) { Console.WriteLine($"SKIP  screenshot {name} (the screen could not be read: {e.Message})"); } // a locked screen or a security prompt on top
    }

    internal static (long Available, long Total) PlentyOfMemory() => (8L << 30, 16L << 30);

    private static string Mb(long bytes) => $"{bytes / 1048576.0:0} MB";

    public async Task RunAsync()
    {
        // Tab sleeping reads Windows' free memory: a test sees "plenty" unless a step says otherwise (SelfTest.Sleep.cs), so
        // how busy this computer is never decides what the checks see.
        MainWindow.MemoryForTest = PlentyOfMemory;
        // Never the person's own profiles: a test that would open them stops here, before anything is written.
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vireo");
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Profiles.Root)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(real)), StringComparison.OrdinalIgnoreCase)
            || Core.ProfileContext.Loaded.Any(p => p.Folder.StartsWith(real, StringComparison.OrdinalIgnoreCase)))
        {
            Console.WriteLine("FAIL  the self-test would use the real profiles folder: stopped");
            Environment.Exit(3);
        }
        // Whatever steps run, and in whatever order, nothing the test downloads ever lands in the person's own Downloads folder.
        var testDownloads = Path.GetFullPath(Path.Combine(outDir, "test-downloads"));
        Directory.CreateDirectory(testDownloads);
        w.Settings.DownloadFolder = testDownloads;
        // The Download button on pages starts off (people turn it on in Settings); the steps that test it turn it on here.
        Check("the Download buttons on pages start off", !w.Settings.PageDownloadButtons);
        w.Settings.PageDownloadButtons = true;
        w.Settings.Commit();
        // Nor does "start with Windows" ever touch Windows' real Run key, and the notification area's messages stay silent.
        MainWindow.AutoStartKey = TestRunKey;
        // Nor Windows' real taskbar pins: the test's apps mend pins in a folder of its own.
        Services.Shell.PinFolders = [Path.GetFullPath(Path.Combine(outDir, "test-pins"))];
        Services.Shell.VireoShortcutFolders = [(Path.GetFullPath(Path.Combine(outDir, "test-shortcuts")), true)];
        TrayIcon.SilentForTest = true;
        try { await RunStepsAsync(); }
        catch (Exception e) { Check("no crash", false, e.ToString()); }
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "selftest.json"), JsonSerializer.Serialize(_results, new JsonSerializerOptions { WriteIndented = true }));
        try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\VireoSelfTest", throwOnMissingSubKey: false); } catch { /* nothing to clean */ }
        Application.Current.Shutdown(_failed ? 1 : 0);
    }

    private async Task RunStepsAsync()
    {
        w.Topmost = true; // so screenshots show the browser, not whatever is in front of it
        w.Left = 60; w.Top = 40; w.Width = 1280; w.Height = 820;
        // With a second monitor connected, every window of the test opens there: the main screen stays free for the person.
        Native.TestScreenWork = Native.Screens().FirstOrDefault(s => !s.Primary)?.Work;
        Native.KeepOnTestScreen(w.Handle);
        if (Native.TestScreenWork is not null) Console.WriteLine("SCREEN  test windows on the second monitor");
        await w.Ready;

        // 1. Start page
        var start = w.Active!;
        await WaitFor(() => start.IsStartPage && start.Title == "New tab");
        Check("start page opens", start.IsStartPage && start.Title == "New tab", $"title='{start.Title}'");
        // Pages run on Windows' WebView2 Runtime, never on an engine of Vireo's own (1.3.0 betas shipped one; it is gone).
        var engineExe = "";
        try { engineExe = System.Diagnostics.Process.GetProcessById((int)start.View!.CoreWebView2.BrowserProcessId).MainModule?.FileName ?? ""; } catch (Exception e) { engineExe = e.Message; }
        Check("pages run on Windows' WebView2 Runtime", engineExe.Contains("EdgeWebView", StringComparison.OrdinalIgnoreCase)
            && !engineExe.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase), $"engine {Engine.Version}");
        await Shot("01-start-page");

        // 2. Real pages in tabs
        var urls = new[] { "/pages/file.html", "/pages/mixed.html", "/pages/spa.html?v=1", "/pages/hls.html" };
        var tabs = new List<Models.BrowserTab>();
        foreach (var u in urls)
        {
            var t = await w.OpenTabAsync(baseUrl + u);
            await WaitFor(() => !t.IsLoading && t.Title.Length > 0);
            tabs.Add(t);
        }
        Check("pages load with their titles", tabs.All(t => t.Title.Contains("test", StringComparison.OrdinalIgnoreCase)), string.Join(" | ", tabs.Select(t => t.Title)));
        Check("the newest tab is showing", w.Active == tabs[^1]);
        await Shot("02-pages-open");

        // 3. Address bar: typed text becomes an address
        w.NavigateActive(new Uri(baseUrl).Authority + "/pages/slow.html");
        await WaitFor(() => w.Active!.Url.EndsWith("/pages/slow.html") && !w.Active.IsLoading);
        Check("typed address opens", w.Active!.Url == baseUrl + "/pages/slow.html", w.Active.Url);

        // 4. Keyboard
        var before = w.AllTabs.Count;
        w.HandleShortcut(Key.T, ModifierKeys.Control);
        await WaitFor(() => w.AllTabs.Count == before + 1 && w.Active!.IsStartPage);
        Check("Ctrl+T opens a tab", w.AllTabs.Count == before + 1 && w.Active!.IsStartPage);
        w.HandleShortcut(Key.W, ModifierKeys.Control);
        await WaitFor(() => w.AllTabs.Count == before);
        Check("Ctrl+W closes it", w.AllTabs.Count == before);
        var closing = w.Active!;
        var closingUrl = closing.Url;
        w.HandleShortcut(Key.W, ModifierKeys.Control);
        await WaitFor(() => w.AllTabs.Count == before - 1);
        w.HandleShortcut(Key.T, ModifierKeys.Control | ModifierKeys.Shift);
        await WaitFor(() => w.AllTabs.Count == before && w.Active!.Url == closingUrl);
        Check("Ctrl+Shift+T brings back the closed page", w.AllTabs.Count == before && w.Active!.Url == closingUrl, closingUrl);
        w.HandleShortcut(Key.D1, ModifierKeys.Control);
        await WaitFor(() => w.Active == w.AllTabs[0]);
        Check("Ctrl+1 goes to the first tab", w.Active == w.AllTabs[0]);

        // 5. Memory: everything awake, then freeze, then free
        await Task.Delay(1500);
        var awake = w.MeasureMemory();
        var target = w.AllTabs[0];
        await w.ActivateAsync(target);
        w.Suspension = new SuspensionSettings(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
        foreach (var t in w.AllTabs.Where(t => t != target)) t.HiddenSince = DateTime.UtcNow - TimeSpan.FromSeconds(5);
        await w.SweepNowAsync();
        var hidden = w.AllTabs.Where(t => t != target).ToList();
        Check("hidden tabs are frozen", hidden.All(t => t.Life == TabLife.Suspended), string.Join(",", hidden.Select(t => t.Life)));
        await Task.Delay(1500);
        var frozen = w.MeasureMemory();

        // Music must not be interrupted.
        var music = hidden[0];
        music.IsPlayingAudio = true;
        foreach (var t in hidden) t.HiddenSince = DateTime.UtcNow - TimeSpan.FromMinutes(30);
        await w.SweepNowAsync();
        Check("a tab playing sound is left alone", music.Life == TabLife.Suspended && music.View is not null);
        Check("the others are freed", hidden.Skip(1).All(t => t.Life == TabLife.Discarded && t.View is null), string.Join(",", hidden.Skip(1).Select(t => t.Life)));
        music.IsPlayingAudio = false;
        music.AudioStoppedAt = DateTime.MinValue; // a stand-in, not real music: no grace for having just played
        await Task.Delay(2500);
        var freed = w.MeasureMemory();
        Console.WriteLine($"MEMORY  all awake: {Mb(awake.Bytes)} ({awake.Processes} processes)  frozen: {Mb(frozen.Bytes)}  freed: {Mb(freed.Bytes)} ({freed.Processes} processes)");
        _results.Add(new { name = "memory", awake = Mb(awake.Bytes), awakeProcesses = awake.Processes, frozen = Mb(frozen.Bytes), freed = Mb(freed.Bytes), freedProcesses = freed.Processes });
        Check("freeing tabs lowers memory", freed.Bytes < awake.Bytes, $"{Mb(awake.Bytes)} -> {Mb(freed.Bytes)}");
        await Shot("03-tabs-asleep");

        // 6. Waking a freed tab brings its page back
        var back = hidden[^1];
        var title = back.Title;
        await w.ActivateAsync(back);
        await WaitFor(() => back.View is not null && !back.IsLoading && back.Title.Length > 0 && back.Life == TabLife.Active);
        Check("a freed tab wakes with its page", back.Life == TabLife.Active && back.Title == title, $"'{title}' -> '{back.Title}'");
        // And a frozen one resumes.
        await w.ActivateAsync(music);
        Check("a frozen tab resumes", music.Life == TabLife.Active && music.View is not null);

        // 7. Menu and memory panel
        w.ShowMenu();
        await Task.Delay(400);
        Check("the menu says how many tabs there are", w.MemoryText.Contains("tab"), w.MemoryText);
        await Shot("04-menu");
        w.HideMenu();

        await Step("layout", RunLayoutStepsAsync);
        await Step("downloads", RunDownloadStepsAsync);
        await Step("blocking", RunBlockingStepsAsync);
        await Step("privacy", RunPrivacyStepsAsync);
        await Step("dialogs", RunDialogStepsAsync);
        await Step("library", RunLibraryStepsAsync);
        await Step("browsing", RunBrowsingStepsAsync);
        await Step("search", RunSearchStepsAsync);
        await Step("hostile", RunHostileStepsAsync);
        await Step("ownpages", RunOwnPagesStepsAsync);
        await Step("sessions", RunSessionStepsAsync);
        await Step("habits", RunHabitStepsAsync);
        await Step("historypanel", RunHistoryPanelStepsAsync);
        await Step("picks", RunPickStepsAsync);
        await Step("studio", RunStudioStepsAsync);
        await Step("round", RunRoundStepsAsync);
        await Step("engineends", RunEngineEndsStepsAsync);
        await Step("extensions", RunExtensionStepsAsync);
        await Step("launch", RunLaunchStepsAsync);
        await Step("streams", RunStreamStepsAsync);
        await Step("hidden", RunHiddenStreamStepsAsync);
        await Step("gestures", RunGestureStepsAsync);
        await Step("smoothscroll", RunSmoothScrollStepsAsync);
        await Step("errorpages", RunErrorPageStepsAsync);
        await Step("permprompt", RunPermissionPromptStepsAsync);
        await Step("popupscroll", RunPopupScrollStepsAsync);
        await Step("appsmooth", RunAppSmoothStepsAsync);
        await Step("wheelfeel", RunWheelFeelAsync);
        await Step("tabswitch", RunTabSwitchStepsAsync);
        await Step("switchstress", RunSwitchStressStepsAsync);
        await Step("stuckstack", RunStuckStackStepsAsync);
        await Step("newtab", RunNewTabTimingAsync);
        await Step("windows", RunWindowStepsAsync);
        await Step("profiles", RunProfileStepsAsync);
        await Step("sleep", RunSleepStepsAsync);
        await Step("closeclick", RunCloseClickStepsAsync);
        await Step("media", RunMediaStepsAsync);
        await Step("youtube", RunYouTubeStepsAsync);
        await Step("home", RunHomeStepsAsync);
        await Step("stress", RunStressStepsAsync);
        await Step("waitchain", RunWaitChainStepAsync);
        if (Only?.Contains("adtest") == true) await Step("adtest", RunAdTestStepsAsync);
        if (Only?.Contains("icons") == true) await Step("icons", RunIconStepsAsync);
        if (Only?.Contains("intel") == true) await Step("intel", RunIntelligenceStepsAsync);
        if (Only?.Contains("sites") == true) await Step("sites", RunSiteSurveyAsync);
        if (Only?.Contains("freezes") == true) await Step("freezes", RunFreezeStepsAsync);
        if (Only?.Contains("netcost") == true) await Step("netcost", RunNetCostStepsAsync);
        if (Only?.Contains("realswitch") == true) await Step("realswitch", RunRealSwitchStepsAsync);
        if (Only?.Contains("scrollprobe") == true) await Step("scrollprobe", RunScrollProbeAsync);
        if (Only?.Contains("enginehang") == true) await Step("enginehang", RunEngineHangStepsAsync);
        if (Only?.Contains("animations") == true) await Step("animations", RunAnimationStepsAsync);
        // The Island, Apps and tab switching, frame by frame as the screen shows them (in every full run).
        await Step("smooth", RunSmoothStepsAsync);
        if (Only?.Contains("showcase") == true) await Step("showcase", RunShowcaseStepsAsync);
        if (Only?.Contains("ambientlab") == true) await Step("ambientlab", RunAmbientLabAsync);
        if (Only?.Contains("crashwrite") == true) await Step("crashwrite", RunCrashWriteAsync);
        if (Only?.Contains("crashread") == true) await Step("crashread", RunCrashReadAsync);
        if (Only?.Contains("dllook") == true) await Step("dllook", RunDownloadsLookAsync);
        await Step("youtubeads", RunYouTubeAdStepsAsync);
        await Step("welcome", RunWelcomeStepsAsync);
        await Step("manager", RunDownloadManagerStepsAsync);
        await Step("settingslook", RunSettingsLookStepsAsync);
        await Step("pagetools", RunPageToolStepsAsync);
        await Step("features", RunFeatureStepsAsync);
        await Step("installoffer", RunInstallOfferStepsAsync);
        await Step("appwindows", RunAppWindowStepsAsync);
        await Step("appzoom", RunAppZoomStepsAsync);
        await Step("topbarpush", RunTopBarPushStepsAsync);
        await Step("topbarintent", RunTopBarIntentStepsAsync);
        await Step("fullscreen", RunFullscreenStepsAsync);
        await Step("panels", RunPanelStepsAsync);
        await Step("updates", RunUpdateStepsAsync);
        await Step("shred", RunShredStepsAsync);
        await Step("keys", RunKeyStepsAsync);
        await Step("shortcuts", RunShortcutStepsAsync);
        await Step("sound", RunSoundStepsAsync);
        await Step("cursor", RunCursorStepsAsync);

        // 8. Many tabs share the width
        for (var i = 0; i < 9; i++) await w.OpenTabAsync(null, activate: false);
        await Shot("05-many-tabs");
        Check("many tabs still fit", w.TabStripWidth <= w.ActualWidth, $"{w.AllTabs.Count} tabs, strip {w.TabStripWidth:0}px of {w.ActualWidth:0}px");
        // Crowded, the row scrolls: "+" stands past it, never over a tab (scrolled to either end).
        foreach (var end in new[] { "0", "1e6" })
        {
            var under = await w.ShellQueryAsync<string>($$"""
                (() => {
                  const strip = document.getElementById('tabs'), plus = document.getElementById('newtab');
                  strip.scrollLeft = {{end}};
                  const p = plus.getBoundingClientRect(), s = strip.getBoundingClientRect();
                  return [...strip.querySelectorAll('.tab')].filter(t => {
                    const r = t.getBoundingClientRect(), l = Math.max(r.left, s.left), rr = Math.min(r.right, s.right);
                    return rr - l > 1 && l < p.right - 1 && rr > p.left + 1;
                  }).length + (strip.contains(plus) ? ' inside the row' : '');
                })()
                """);
            Check($"\"+\" never covers a tab (row scrolled to its {(end == "0" ? "start" : "end")})", under == "0", under ?? "no answer");
        }
        await w.ShellQueryAsync<string>("(() => { document.getElementById('tabs').scrollLeft = 0; return ''; })()");
        // The wheel over a full row glides it along: one notch about a tab (120 px), in many small steps, settled quickly.
        // Pages still loading behind it can bring the shown tab back into view half way (as they should): measured again then.
        for (var attempt = 1; ; attempt++)
        {
            await Task.Delay(300);
            // The row may still be gliding to keep the shown tab in view (a tab that finished loading late): a notch then adds
            // to that glide, as it should. The check starts from a row at rest at its start.
            for (var tries = 0; tries < 12; tries++)
            {
                var at = await w.ShellQueryAsync<double>("document.getElementById('tabs').scrollLeft");
                await Task.Delay(250);
                if (at == 0 && await w.ShellQueryAsync<double>("document.getElementById('tabs').scrollLeft") == 0) break;
                await w.ShellQueryAsync<string>("(() => { document.getElementById('tabs').scrollLeft = 0; return ''; })()");
                await Task.Delay(250);
            }
            await w.ShellQueryAsync<string>("""
                (() => { const s = document.getElementById('tabs'); window.__glide = []; const t0 = performance.now();
                  const f = () => { window.__glide.push(s.scrollLeft); if (performance.now() - t0 < 1000) requestAnimationFrame(f); }; requestAnimationFrame(f);
                  s.dispatchEvent(new WheelEvent('wheel', { deltaY: 100, deltaMode: 0, bubbles: true, cancelable: true })); return ''; })()
                """);
            await Task.Delay(1200);
            var glide = await w.ShellQueryAsync<string>("""
                (() => { const g = window.__glide || [], end = g[g.length - 1] ?? 0, max = document.getElementById('tabs').scrollWidth - document.getElementById('tabs').clientWidth;
                  const steps = new Set(g.map(v => Math.round(v))).size, firstFull = g.findIndex(v => Math.abs(v - end) < 1);
                  return JSON.stringify({ end: Math.round(end), steps, framesToSettle: firstFull, max: Math.round(max) }); })()
                """) ?? "{}";
            using var gd = System.Text.Json.JsonDocument.Parse(glide);
            var gend = gd.RootElement.TryGetProperty("end", out var ge) ? ge.GetInt32() : 0;
            var gmax = gd.RootElement.TryGetProperty("max", out var gm) ? gm.GetInt32() : 0;
            var gsteps = gd.RootElement.TryGetProperty("steps", out var gs) ? gs.GetInt32() : 0;
            var glides = gend >= Math.Min(110, gmax - 1) && gend <= 130 && gsteps >= 6;
            if (!glides && attempt < 3) continue;
            Check("a wheel notch glides the full tab row along about one tab, in many small steps", glides, glide);
            await w.ShellQueryAsync<string>("(() => { document.getElementById('tabs').scrollLeft = 0; return ''; })()");
            break;
        }

        // A window that starts with many tabs at once (Vireo opening with the last session): the interface learns all of them
        // in one go, already crowded ("+" outside the row). Every tab shows, and the one you were on is in view.
        {
            var many = Enumerable.Range(1, 16).Select(i => new SessionTab($"{baseUrl}/pages/slow.html?restored={i}", $"Restored {i}", false)).ToList();
            var win = w.OpenWindow(async x => await x.RestoreSessionAsync(new SessionState(many, 14)));
            await win.Ready;
            await WaitFor(() => win.AllTabs.Count >= 16, 8000);
            await Task.Delay(1500);
            var drawn = await win.ShellQueryAsync<string>("""
                (() => {
                  const strip = document.getElementById('tabs'), s = strip.getBoundingClientRect();
                  const tabs = [...strip.querySelectorAll('.tab')], on = strip.querySelector('.tab.active');
                  const r = on && on.getBoundingClientRect();
                  return tabs.length + ' tabs; shown one ' + (!r ? 'missing' : r.left >= s.left - 1 && r.right <= s.right + 1 ? 'in view' : 'out of view') + ' (#' + (tabs.indexOf(on) + 1) + ')';
                })()
                """) ?? "no answer";
            Check("a window starting with many tabs shows every one", drawn.StartsWith($"{win.AllTabs.Count} tabs"), drawn);
            Check("and the one you were on is in view", drawn.Contains("in view") && drawn.Contains("(#15)"), drawn);
            // The window's state comes again on every focus change (the strip is put in its place again): "+" stays at the row's end.
            win.PushWindow();
            await Task.Delay(400);
            var plus = await win.ShellQueryAsync<string>("""
                (() => { const s = document.getElementById('tabs'), n = document.getElementById('newtab');
                  return (s.nextElementSibling === n || n.parentElement === s ? 'after' : 'elsewhere') + ' ' + Math.round(n.getBoundingClientRect().left - s.getBoundingClientRect().right); })()
                """) ?? "no answer";
            Check("\"+\" stays at the end of a full row when the window's state comes again", plus.StartsWith("after"), plus);
            await Shot("05b-many-tabs-restored");
            win.Close();
            await Task.Delay(800);
        }

        // 9. Window buttons
        w.WindowState = WindowState.Maximized;
        await Task.Delay(500);
        await Shot("06-maximized");
        w.WindowState = WindowState.Normal;
        Check("window maximizes and restores", w.WindowState == WindowState.Normal);

        // 10. It kills the browser engine, which every other test would notice
        await RunRecoveryStepsAsync();

        // Whole tasks with the real pointer and keys, across windows (before the browser is closed below).
        await Step("journeys", RunJourneysAsync);
        // 11. Last of all: it closes the test's window (the browser goes, only the downloader stays, then the browser comes back).
        await Step("background", RunBackgroundStepsAsync);
        // Then the Apps popup with the browser closed for real (after the background steps, which close the test's window).
        await Step("appspopup", RunAppsPopupStepsAsync);
    }
}
