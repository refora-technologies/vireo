using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Vireo.Controls;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>Where the self-test's "start with Windows" goes: a key of its own, never Windows' real Run key.</summary>
    internal const string TestRunKey = @"Software\VireoSelfTest\Run";

    /// <summary>
    /// The welcome page: it opens (once), its demos run, picking a side saves the look, and Start browsing goes to the
    /// start page. A page that is not the welcome cannot send its messages.
    /// </summary>
    private async Task RunWelcomeStepsAsync()
    {
        w.Settings.WelcomeSeen = 0;
        w.Settings.Commit();
        Check("a profile that has not seen the welcome is due for it", w.WelcomeIsDue);
        await w.OpenWelcomeForTestAsync();
        var tab = w.Active!;
        for (var i = 0; i < 60 && await w.EvalAsync(tab, "!!document.getElementById('done')") != "true"; i++) await Task.Delay(200);
        await Task.Delay(3200); // the line has become the bird
        var opened = await w.EvalAsync(tab, "!!document.querySelector('.hello canvas') && document.querySelector('.hello').classList.contains('in')");
        Check("the welcome page opens, with its bird", opened == "true", opened);
        // The bird says who it is: no name written under it.
        var named = await w.EvalAsync(tab, "document.querySelector('.hello').innerText.includes('Vireo')");
        Check("and no name written on it", named == "false", named);
        Check("and is then marked as seen (shown once)", !w.WelcomeIsDue, $"seen {w.Settings.WelcomeSeen}");
        await Shot("70-welcome");
        Check("the welcome starts in Vireo's teal", (await w.EvalAsync(tab, "getComputedStyle(document.documentElement).getPropertyValue('--sig').trim()")).Contains("3DDBB9", StringComparison.OrdinalIgnoreCase));

        // Get started asks the colours first; Grey recolours the page at once and is saved; Teal goes back.
        var colors = w.Settings.ColorTheme;
        await w.EvalAsync(tab, "document.getElementById('show').click()");
        await Task.Delay(700);
        Check("Get started asks the colours first", await w.EvalAsync(tab, "!document.getElementById('pick').hidden && document.getElementById('show').hidden") == "true");
        await Shot("70b-welcome-colours");
        await w.EvalAsync(tab, "document.querySelector('#pick [data-c=\"windows\"]').click()");
        await WaitFor(() => App.GreyMark, 4000);
        await Task.Delay(700);
        Check("picking Grey shows it at once: the page and Vireo's bird everywhere", App.GreyMark
            && await w.EvalAsync(tab, "document.documentElement.classList.contains('grey')") == "true");
        Check("but keeps nothing until Continue", w.Settings.ColorTheme == colors, w.Settings.ColorTheme);
        Check("and Continue with Grey is offered", (await w.EvalAsync(tab, "document.getElementById('pickGo').hidden ? '' : document.getElementById('pickGo').textContent")).Contains("Grey"));
        await Shot("70c-welcome-grey-picked");
        await w.EvalAsync(tab, "document.querySelector('#pick [data-c=\"vireo\"]').click()");
        await WaitFor(() => !App.GreyMark, 4000);
        await Task.Delay(700); // the page changes after its short fade
        Check("picking Teal again brings Vireo's colours and bird back", !App.GreyMark && await w.EvalAsync(tab, "document.documentElement.classList.contains('grey')") == "false");
        await w.EvalAsync(tab, "document.querySelector('#pick [data-c=\"windows\"]').click()");
        await Task.Delay(500);
        await w.EvalAsync(tab, "document.getElementById('pickGo').click()");
        await WaitFor(() => w.Settings.ColorTheme == "windows", 4000);
        Check("Continue keeps the one picked", w.Settings.ColorTheme == "windows", w.Settings.ColorTheme);
        Check("and the whole browser wears Grey at once, without starting again", App.WindowsTheme && App.GreyMark
            && w.Mica == (Host.Surface.CanUseMaterial && !App.BlackLook && Environment.GetEnvironmentVariable("VIREO_NOMICA") != "1"), $"grey {App.WindowsTheme}, mica {w.Mica}");
        Check("and Windows' own window buttons stay hidden under Vireo's on Grey", !w.Mica || !w.SystemButtonsForTest);
        await Task.Delay(1200);
        await Shot("70d-welcome-grey");
        w.Settings.ColorTheme = colors;
        w.Settings.Commit();
        App.ChangeLook(w.Settings.Look, colors);
        Check("and back to Teal, live too", !App.WindowsTheme && !App.GreyMark && !w.Mica, $"grey {App.WindowsTheme}, mica {w.Mica}");
        Check("and the system menu style is back for the plain frame", w.SystemButtonsForTest);

        async Task Section(string k, int wait)
        {
            await w.EvalAsync(tab, $"document.querySelector('.sec[data-k=\"{k}\"]').scrollIntoView({{ behavior: 'auto' }})");
            await Task.Delay(wait);
        }
        // Continue went on to the blocking demo by itself: its ads come back with the switch off.
        await Section("blocking", 0);
        for (var i = 0; i < 40 && await w.EvalAsync(tab, "document.querySelector('.site.news').classList.contains('ads')") != "true"; i++) await Task.Delay(150);
        Check("the blocking demo puts the ads back with the switch off", await w.EvalAsync(tab, "document.querySelector('.site.news').classList.contains('ads')") == "true");
        await Shot("71-welcome-blocking");

        var look = w.Settings.Look;
        // Vireo Downloads and Apps: their choices are the real settings, at once, and their small pictures follow.
        var was = (Manager: w.Settings.DownloadManager, Offer: w.Settings.WatchClipboard, w.Settings.Torrents, Player: MainWindow.AppsNowPlaying, Controls.PrismWidget.Home);
        async Task Press(string selector) { await w.EvalAsync(tab, $"document.querySelector('{selector}').click()"); await Task.Delay(500); }
        await Section("vdl", 2600);
        Check("the tour says where downloads go", await w.EvalAsync(tab, "document.getElementById('dlPath').title") == System.Text.Json.JsonSerializer.Serialize(w.Settings.DownloadFolder), w.Settings.DownloadFolder);
        await Press("[data-opt=manager]");
        Check("Keep it by the clock is the download manager's setting", w.Settings.DownloadManager != was.Manager
            && await w.EvalAsync(tab, "!document.querySelector('.dlico').classList.contains('off')") == "true");
        await Press("[data-opt=offer]");
        Check("Offer links you copy is its setting", w.Settings.WatchClipboard != was.Offer);
        await Press("[data-opt=torrents]");
        Check("Torrents off takes them out of the picture too", w.Settings.Torrents != was.Torrents
            && await w.EvalAsync(tab, "document.querySelector('.row.tor').classList.contains('off')") == "true");
        await Shot("71b-welcome-downloads");
        await Section("apps", 2600);
        await Press("[data-seg=player] [data-v=open]");
        await Press("[data-seg=home] [data-v=favs]");
        Check("what Apps shows, and its player, are chosen in the tour", MainWindow.AppsNowPlaying == "open" && Controls.PrismWidget.Home == "favs", $"{MainWindow.AppsNowPlaying} {Controls.PrismWidget.Home}");
        await Shot("71c-welcome-apps");
        (w.Settings.DownloadManager, w.Settings.WatchClipboard, w.Settings.Torrents) = (was.Manager, was.Offer, was.Torrents);
        w.Settings.Commit();
        MainWindow.ApplyDownloadManagerChoices();
        MainWindow.AppsNowPlaying = was.Player;
        Controls.PrismWidget.SetHome(was.Home);
        await Section("look", 900);
        var sides = await w.EvalAsync(tab, "[...document.querySelectorAll('.split .side')].map(s => s.dataset.t).join(',')");
        Check("the look is three sides: black, dark and light", sides == "\"black,dark,light\"", sides);
        await w.EvalAsync(tab, "document.querySelector('.side.black').click()");
        await WaitFor(() => w.Settings.Look == "black", 5000);
        Check("picking a side saves the look", w.Settings.Look == "black", w.Settings.Look);
        Check("and the browser wears it at once, without starting again", App.BlackLook && App.CurrentLook == "black", App.CurrentLook);
        Check("and the other two sides give way", await w.EvalAsync(tab, "document.querySelectorAll('.split .side.gone').length === 2 && !document.querySelector('.side.black').classList.contains('gone')") == "true");
        await Task.Delay(1400);
        Check("then the page says it is set, in the new look", await w.EvalAsync(tab, "document.querySelector('.look').classList.contains('done') && document.documentElement.dataset.theme === 'dark' && document.documentElement.classList.contains('black') && getComputedStyle(document.body).backgroundColor === 'rgb(0, 0, 0)'") == "true");
        await Shot("72-welcome-set");

        // Another page cannot change the look through the welcome's messages.
        var other = await w.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !other.IsLoading && other.Title.Length > 0);
        await w.EvalAsync(other, "chrome.webview.postMessage({ t: 'welcome-look', look: 'dark' })");
        await Task.Delay(800);
        Check("a web page's message to the welcome is ignored", w.Settings.Look == "black", w.Settings.Look);
        await w.CloseTabAsync(other);
        await w.ActivateAsync(tab);

        w.Settings.Look = look; // back as it was, so the rest runs in the look it started in
        w.Settings.Commit();
        App.ChangeLook(look, w.Settings.ColorTheme);
        Check("the look goes back live as well", App.CurrentLook == App.LookFor(look), App.CurrentLook);
        await w.EvalAsync(tab, "document.getElementById('done').click()");
        // Someone new gets this version's news after the welcome (when it has a page), then the start page.
        if (MainWindow.HasWhatsNewPage)
        {
            await WaitFor(() => MainWindow.IsWhatsNewAddress(tab.View?.CoreWebView2?.Source), 5000);
            await Task.Delay(2200);
            Check("after the welcome comes what is new in this version", await w.EvalAsync(tab, "document.querySelector('.hello').classList.contains('in') && document.getElementById('lead').textContent.startsWith('You are set')") == "true");
            await Shot("73b-whats-new-after-welcome");
            await w.EvalAsync(tab, "document.querySelector('[data-done]').click()");
        }
        await WaitFor(() => tab.IsStartPage && tab.View?.CoreWebView2?.Source.Split('#')[0].EndsWith("/newtab.html") == true, 5000);
        Check("\"Start browsing\" goes to the start page", tab.View?.CoreWebView2?.Source.Split('#')[0].EndsWith("/newtab.html") == true, tab.View?.CoreWebView2?.Source);
    }

    /// <summary>
    /// The download manager at work: a copied link offered from the notification area and downloaded with one click, the
    /// same link carrying on its unfinished download, files sorted by type, a checksum checked, "when done" with its
    /// cancelable warning, and Vireo started as the downloader alone (no page engine at all).
    /// </summary>
    private async Task RunDownloadManagerStepsAsync()
    {
        var folder = Path.Combine(outDir, "manager-downloads");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        // Not a download manager, nothing downloading: both icons are there by the clock anyway, whenever Vireo runs.
        w.Settings.DownloadManager = false;
        w.Settings.WatchClipboard = false;
        w.Settings.Commit();
        MainWindow.ApplyDownloadManagerChoices();
        Check("with the browser open and nothing downloading, the Apps and Downloads icons are both by the clock",
            MainWindow.TrayShown && MainWindow.DownloadsTrayShown, $"apps {MainWindow.TrayShown}, downloads {MainWindow.DownloadsTrayShown}");
        w.Settings.DownloadFolder = folder;
        w.Settings.DownloadManager = true;
        w.Settings.Commit();
        MainWindow.ApplyDownloadManagerChoices();
        Check("as a download manager, the downloader's icon stays while the browser is open", MainWindow.TrayShown);

        // A copied link: "Download this?" from the notification area; a click downloads it.
        MainWindow.OfferCopiedLinkForTest(new Uri(baseUrl + "/generated/400000.bin"));
        Check("a copied link is offered", MainWindow.TrayLastBalloon?.StartsWith("Download this?") == true, MainWindow.TrayLastBalloon);
        MainWindow.ClickBalloonForTest();
        var offered = await Finish(i => i.Url == baseUrl + "/generated/400000.bin", 30000);
        Check("and one click downloads it", offered is { State: DownloadState.Completed }, $"{offered?.State} {offered?.Error}");
        MainWindow.OfferCopiedLinkForTest(new Uri(baseUrl + "/generated/400000.bin"));
        Check("the same link is not offered twice", MainWindow.TrayLastBalloon?.StartsWith("Download this?") != true, MainWindow.TrayLastBalloon);

        // Same link, same download.
        var slow = baseUrl + "/generated/20000000.bin?throttle=400";
        var first = w.Downloads.Add(new DownloadRequest(slow));
        await WaitFor(() => first.Downloaded > 100_000, 15000);
        w.Downloads.Pause(first);
        await WaitFor(() => first.State == DownloadState.Paused, 5000);
        var count = w.Downloads.Items.Count;
        var (ok, said) = await w.QuickDownloadAsync(slow);
        Check("pasting the link of an unfinished download carries it on", ok && said.Contains("carries on") && w.Downloads.Items.Count == count && first.IsActive, said);
        w.Downloads.Cancel(first);

        // Sorted by type.
        w.Settings.SortByType = true;
        w.Settings.Commit();
        var video = w.Downloads.Add(new DownloadRequest(baseUrl + "/generated/300000.bin", "clip.mp4"));
        var other = w.Downloads.Add(new DownloadRequest(baseUrl + "/generated/300001.bin", "data.bin"));
        await WaitFor(() => video.State == DownloadState.Completed && other.State == DownloadState.Completed, 30000);
        Check("with sorting on, a video goes in the Video folder", video.FinalPath == Path.Combine(folder, "Video", "clip.mp4") && File.Exists(video.FinalPath), video.FinalPath);
        Check("and other files stay in the download folder", other.FinalPath == Path.Combine(folder, "data.bin"), other.FinalPath);
        w.Settings.SortByType = false;
        w.Settings.Commit();

        // The checksum box under a finished download.
        var panel = new DownloadList(() => [(w.Downloads, null)]);
        var host = new Window { Content = panel, Background = UiKit.Brush("Surface1"), Width = 400, Height = 600, Left = -4000, Top = 0, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        host.Show();
        await Task.Delay(500);
        var box = panel.OpenChecksumForTest(other.Id)!;
        await Task.Delay(300);
        box.PasteForTest(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(other.FinalPath))));
        await box.CheckForTestAsync();
        Check("a checksum from the site that matches says so", box.Said.StartsWith("It matches"), box.Said);
        await Task.Delay(400); // drawn with its answer
        host.UpdateLayout();
        SavePicture(host, "72-checksum.png");
        box.PasteForTest(new string('a', 64));
        await box.CheckForTestAsync();
        Check("one that does not match warns", box.Said.StartsWith("It does not match"), box.Said);
        box.PasteForTest("not a checksum");
        await box.CheckForTestAsync();
        Check("and something else is explained", box.Said.StartsWith("That is not a checksum"), box.Said);
        host.Close();

        // When done: a minute's warning (here three seconds), Cancel in front; it happens once.
        AfterDownloads? acted = null;
        WhenDoneCountdown? countdown = null;
        var warn = WhenDone.Warn;
        WhenDone.ActForTest = what => acted = what;
        WhenDone.Warn = what => { countdown = new WhenDoneCountdown(what, TimeSpan.FromSeconds(3)) { Left = -4000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false }; return countdown.Run(); };
        try
        {
            var a = w.Downloads.Add(new DownloadRequest(baseUrl + "/generated/2000000.bin?throttle=1000"));
            WhenDone.Choose(AfterDownloads.ShutDown, w.Downloads);
            await WaitFor(() => countdown is not null, 30000);
            Check("when everything has finished, the shut-down warning appears", countdown is not null && a.State == DownloadState.Completed, a.State.ToString());
            await Task.Delay(600);
            SavePicture(countdown, "73-when-done.png");
            countdown?.Press(false);
            await Task.Delay(500);
            Check("Cancel stops it, and the choice is used up", acted is null && WhenDone.Choice == AfterDownloads.Nothing, $"{acted} {WhenDone.Choice}");

            countdown = null;
            var b = w.Downloads.Add(new DownloadRequest(baseUrl + "/generated/1000000.bin?throttle=1000"));
            WhenDone.Choose(AfterDownloads.Sleep, w.Downloads);
            await WaitFor(() => acted is not null, 40000);
            Check("left alone, the warning runs out and the computer would sleep", acted == AfterDownloads.Sleep && b.State == DownloadState.Completed, $"{acted} {b.State}");

            acted = null;
            WhenDone.Choose(AfterDownloads.ShutDown, w.Downloads);
            await Task.Delay(5000);
            Check("chosen while nothing runs, nothing happens", acted is null && countdown?.IsVisible != true);
            WhenDone.Choose(AfterDownloads.Nothing, w.Downloads);
        }
        finally
        {
            WhenDone.ActForTest = null;
            WhenDone.Warn = warn;
        }

        w.Settings.DownloadManager = false;
        w.Settings.Commit();
        MainWindow.ApplyDownloadManagerChoices();

        // "Vireo.exe --downloads --quiet" (what Windows starts at sign-in), in a profile of its own: only the downloader,
        // light, and without the page engine; a second start hands over to it instead of starting another.
        var profile = Path.GetFullPath(Path.Combine(outDir, "downloader-only"));
        if (Directory.Exists(profile)) Directory.Delete(profile, true);
        Directory.CreateDirectory(profile);
        var info = new ProcessStartInfo(Environment.ProcessPath!, "--downloads --quiet") { UseShellExecute = false };
        info.Environment["VIREO_DATA"] = profile;
        using var alone = Process.Start(info)!;
        await Task.Delay(7000);
        alone.Refresh();
        var set = alone.HasExited ? 0 : alone.WorkingSet64;
        Check("the downloader starts on its own and keeps running", !alone.HasExited && Directory.Exists(Path.Combine(profile, "downloads")) && !File.Exists(Path.Combine(profile, "crash.log")),
            File.Exists(Path.Combine(profile, "crash.log")) ? File.ReadAllText(Path.Combine(profile, "crash.log"))[..Math.Min(300, (int)new FileInfo(Path.Combine(profile, "crash.log")).Length)] : "");
        Check("with no browser window", alone.MainWindowHandle == IntPtr.Zero);
        Check("without the page engine", !Directory.Exists(Path.Combine(profile, "EBWebView")));
        Console.WriteLine($"MEMORY  downloader started alone: {set / 1048576} MB in use");
        Check("light: under 100 MB in use", set is > 0 and < 100L * 1024 * 1024, $"{set / 1048576} MB");
        var second = new ProcessStartInfo(Environment.ProcessPath!, "--downloads --quiet") { UseShellExecute = false };
        second.Environment["VIREO_DATA"] = profile;
        using (var again = Process.Start(second)!)
        {
            var handed = again.WaitForExit(10000);
            Check("starting it again hands over to the running one", handed && again.ExitCode == 0 && !alone.HasExited);
        }
        try { alone.Kill(); alone.WaitForExit(5000); } catch { /* already gone */ }
    }
}
