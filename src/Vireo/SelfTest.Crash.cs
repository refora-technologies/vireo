using System.Diagnostics;
using System.IO;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The crash test, in two runs on the same test folder (VIREO_SELFTEST_RESTORE=1 for both, so the session is really saved
// and the second run starts the way Vireo does):
//   1. VIREO_STEPS=crashwrite: three windows, a tab with pages behind it, a muted tab, a window closed whole; then the
//      process is killed outright (no closing, no last save: as a crash or a power cut).
//   2. VIREO_STEPS=crashread: everything is checked to be back. With VIREO_FRESH=1 in both runs, "Start fresh" is set:
//      nothing comes back by itself, Vireo offers the tabs instead.
internal sealed partial class SelfTest
{
    private static bool FreshTest => Environment.GetEnvironmentVariable("VIREO_FRESH") == "1";
    private static bool QuitTest => Environment.GetEnvironmentVariable("VIREO_QUIT") == "1";
    private string P(string x) => $"{baseUrl}/pages/slow.html?crash={x}";

    private async Task RunCrashWriteAsync()
    {
        w.Settings.RestoreTabs = !FreshTest;
        w.Settings.Commit();
        // A tab with three pages behind it.
        var walk = await w.OpenTabAsync(P("a1"));
        await WaitFor(() => !walk.IsLoading);
        foreach (var x in new[] { "a2", "a3", "a4" }) { w.Navigate(walk, P(x)); await WaitFor(() => !walk.IsLoading && walk.Url.EndsWith(x)); }
        await WaitFor(() => walk.Trail.Back()?.Count >= 3, 4000);
        // A muted tab.
        var muted = await w.OpenTabAsync(P("muted"), activate: false);
        muted.IsMuted = true;
        await w.ActivateAsync(walk);
        // Two more windows, and one closed whole.
        MainWindow Open(params string[] xs)
        {
            var tabs = xs.Select(x => new SessionTab(P(x), "Page " + x, false)).ToList();
            return w.OpenWindow(async win => await win.RestoreSessionAsync(new SessionState(tabs, 0)));
        }
        var second = Open("b1", "b2");
        var third = Open("c1", "c2", "c3");
        var gone = Open("d1", "d2");
        foreach (var x in new[] { second, third, gone }) await x.Ready;
        await WaitFor(() => gone.AllTabs.Count >= 2 && third.AllTabs.Count >= 3, 8000);
        gone.Close();
        await WaitFor(() => w.RecentlyClosed.FirstOrDefault()?.Window is not null, 4000);
        await Task.Delay(500);
        w.SaveSession(now: true); // what the 2-second timer would have written by now
        var saved = SessionStore.Load(Path.Combine(w.Profile.Folder, "session.json"), w.Profile.Vault);
        Check("the session on disk has every window before the crash", saved is { WindowCount: 3 }, $"{saved?.WindowCount} windows, {saved?.TabCount} tabs");
        Check("and it is not readable as text", Vault.IsLockedFile(Path.Combine(w.Profile.Folder, "session.json")));
        if (QuitTest)
        {
            // Quit Vireo properly with all three windows open: the windows close one by one, and every one must come back.
            // (Quitting ends the process here: the read run checks what was kept.) The file is removed first, so what is
            // found next time can only have been written by the quit.
            SessionStore.DeleteCurrent(Path.Combine(w.Profile.Folder, "session.json"));
            Console.WriteLine("PASS  crashwrite done: quitting now");
            Console.Out.Flush();
            MainWindow.QuitAll();
            // Every window closed at once, while Vireo knew it was quitting; Vireo ends by itself from here (nothing is killed,
            // so the next start must not think it crashed).
            Console.WriteLine($"{(MainWindow.NormalWindows.Count == 0 ? "PASS" : "FAIL")}  quitting closes every window at once  {MainWindow.NormalWindows.Count} still open");
            Console.Out.Flush();
            await Task.Delay(Timeout.Infinite);
        }
        File.WriteAllText(w.Profile.RunningMarker, Environment.ProcessId.ToString()); // as a normal start leaves it
        Console.WriteLine("PASS  crashwrite done: the process is killed now");
        Console.Out.Flush();
        Process.GetCurrentProcess().Kill(); // no closing, no last save
    }

    private async Task RunCrashReadAsync()
    {
        // The restored windows open on their own after the start: give them a moment.
        await WaitFor(() => MainWindow.NormalWindows.Count >= (FreshTest ? 1 : 3), 10000);
        var all = MainWindow.NormalWindows.SelectMany(x => x.AllTabs).ToList();
        var toast = MainWindow.NormalWindows.Select(x => x.LastToastForTest).FirstOrDefault(t => t is { Title: "Vireo closed unexpectedly" });
        if (FreshTest)
        {
            Check("with Start fresh, nothing comes back by itself after a crash", MainWindow.NormalWindows.Count == 1 && !all.Any(t => t.Url.Contains("crash=")), string.Join(", ", all.Select(t => t.Url)));
            Check("Vireo offers the tabs instead", toast is { } o && o.Actions.Any(a => a.StartsWith("Restore ") && a.EndsWith(" tabs")), toast is { } t1 ? $"{t1.Detail} [{string.Join("|", t1.Actions)}]" : "no notice");
            return;
        }
        Check("after a crash every window comes back", MainWindow.NormalWindows.Count == 3, $"{MainWindow.NormalWindows.Count} windows");
        foreach (var x in new[] { "a4", "muted", "b1", "b2", "c1", "c2", "c3" })
            Check($"tab {x} is back", all.Any(t => t.Url.EndsWith("crash=" + x)), string.Join(", ", all.Select(t => t.Url.Split('=').Last())));
        Check("the closed window is not opened again", !all.Any(t => t.Url.Contains("crash=d")));
        if (QuitTest) Check("after a proper quit there is no crash notice", toast is null, toast?.Title ?? "");
        else Check("the person is told", toast is { Detail: "Your tabs are back." }, toast?.Title ?? "no notice");
        var walk = all.FirstOrDefault(t => t.Url.EndsWith("crash=a4"));
        Check("a tab's pages behind it come back", walk?.Trail.Back()?.Select(s => s.Url.Split('=').Last()).SequenceEqual(new[] { "a3", "a2", "a1" }) == true,
            string.Join(",", walk?.Trail.Back()?.Select(s => s.Url.Split('=').Last()) ?? []));
        Check("a muted tab is still muted", all.FirstOrDefault(t => t.Url.EndsWith("crash=muted"))?.IsMuted == true);
        var closed = w.RecentlyClosed.FirstOrDefault(c => c.Window is not null);
        Check("the window closed before the crash is still in Recently closed", closed?.Window?.Tabs.Count == 2, closed is null ? "none" : MainWindow.ClosedLabel(closed));
        if (QuitTest)
            Check("quitting put none of the open windows in Recently closed", w.RecentlyClosed.Count(c => c.Window is not null) == 1,
                string.Join(" | ", w.RecentlyClosed.Where(c => c.Window is not null).Select(MainWindow.ClosedLabel)));
        Check("an earlier session was kept at start", SessionStore.Backups(Path.Combine(w.Profile.Folder, "session.json"), w.Profile.Vault, count: true).Any(b => b.Tabs >= 7));
        // Back works on the restored tab (past what the engine knows).
        if (walk is not null)
        {
            var owner = MainWindow.NormalWindows.First(x => x.AllTabs.Contains(walk));
            await owner.ActivateAsync(walk);
            await WaitFor(() => walk.View is not null && !walk.IsLoading, 8000);
            await WaitFor(() => walk.CanGoBack, 4000);
            owner.HandleShortcut(System.Windows.Input.Key.Left, System.Windows.Input.ModifierKeys.Alt);
            await WaitFor(() => !walk.IsLoading && walk.Url.EndsWith("crash=a3"), 6000);
            Check("Back on a restored tab goes to the page before it", walk.Url.EndsWith("crash=a3"), walk.Url);
        }
    }
}
