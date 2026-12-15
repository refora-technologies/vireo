using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Interop;
using MonoTorrent;
using MonoTorrent.Client;
using Vireo.Controls;
using Vireo.Downloads;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The downloader as an app of its own (2026-12-15): the Downloads window (Studio) with its rail, list, details and taskbar
    /// progress; Add links; a torrent added through its sheet, downloaded from a peer on this computer and shared back; the
    /// flyout's way to the window; the Downloads panel's button and Ctrl+Shift+J.
    /// </summary>
    private async Task RunStudioStepsAsync()
    {
        var engine = w.Downloads;
        foreach (var old in engine.Items.ToList()) engine.Remove(old);

        async Task StudioShot(string name, Window window)
        {
            // On screen for the picture, in front, then back out of the way.
            var (left, top) = (window.Left, window.Top);
            window.Left = w.Left + 20;
            window.Top = w.Top + 20;
            window.Topmost = true;
            await Task.Delay(700);
            try
            {
                using var bmp = Native.CaptureOwnWindows(new WindowInteropHelper(window).Handle);
                Directory.CreateDirectory(outDir);
                bmp.Save(Path.Combine(outDir, name + ".png"), ImageFormat.Png);
            }
            catch (Exception e) { Console.WriteLine($"SKIP  screenshot {name} ({e.Message})"); }
            finally { window.Topmost = false; window.Left = left; window.Top = top; }
        }

        // ---- The window, from the browser: Ctrl+Shift+J ----
        Check("Ctrl+Shift+J is the Downloads window's key", Services.Shortcuts.Label("downloadswindow") == "Ctrl+Shift+J", Services.Shortcuts.Label("downloadswindow"));
        w.RunCommand("downloadswindow");
        await WaitFor(() => MainWindow.StudioForTest is { IsVisible: true }, 5000);
        var studio = MainWindow.StudioForTest;
        Check("the Downloads window opens", studio is { IsVisible: true });
        if (studio is null) return;
        Check("it has a taskbar button of its own", studio.ShowInTaskbar && studio.Title == "Vireo Downloads");
        studio.Width = 1180;
        studio.Height = 760;
        await Task.Delay(600);
        Check("with nothing yet, the list says how to add", studio.ShownForTest.Count == 0);

        // ---- Downloads in it ----
        var slow = engine.Add(new DownloadRequest($"{baseUrl}/clip.mp4?throttle=20", "Night Studio sessions, vol. 3.mp4"));
        var done = engine.Add(new DownloadRequest($"{baseUrl}/fractal.jpg", "fractal.jpg"));
        await WaitFor(() => done.State == DownloadState.Completed && slow.State == DownloadState.Downloading && slow.Downloaded > 0, 15000);
        await Task.Delay(1200);
        Check("both are listed", studio.ShownForTest.Count == 2, string.Join(",", studio.ShownForTest));
        Check("the running one is chosen", studio.SelectedForTest == slow.Id, studio.SelectedForTest);
        var details = studio.DetailsTextForTest;
        Check("its details show how far it is and where it came from", details.Contains('%') && details.Contains("About it") && details.Contains("Saved to"), details.Length > 300 ? details[..300] : details);
        Check("the rail counts them", studio.CountsForTest.Contains("all=2") && studio.CountsForTest.Contains("live=1") && studio.CountsForTest.Contains("done=1"), studio.CountsForTest);
        Check("the kinds that have downloads show", studio.CountsForTest.Contains("k:Video=1") && studio.CountsForTest.Contains("k:Pictures=1") && !studio.CountsForTest.Contains("k:Music"), studio.CountsForTest);
        Check("the taskbar button shows the progress", studio.TaskbarProgressForTest is > 0 and < 1, $"{studio.TaskbarProgressForTest:0.00}");
        await StudioShot("studio-window", studio);

        studio.NavForTest = "done";
        Check("Finished shows only what is done", studio.ShownForTest.SequenceEqual([done.Id]), string.Join(",", studio.ShownForTest));
        studio.NavForTest = "k:Video";
        Check("a kind shows only its own", studio.ShownForTest.SequenceEqual([slow.Id]));
        studio.NavForTest = "all";
        studio.SearchForTest = "fractal";
        await Task.Delay(200);
        Check("search narrows the list", studio.ShownForTest.SequenceEqual([done.Id]), string.Join(",", studio.ShownForTest));
        studio.SearchForTest = "";
        studio.SelectForTest(done.Id);
        Check("a finished one offers Open and Show in folder", studio.DetailsTextForTest.Contains("Open") && studio.DetailsTextForTest.Contains("Show in folder"), studio.DetailsTextForTest);
        engine.Pause(slow);
        studio.SelectForTest(slow.Id);
        await Task.Delay(700);
        Check("a paused one offers Resume", studio.DetailsTextForTest.Contains("Resume") && studio.DetailsTextForTest.Contains("Paused"), studio.DetailsTextForTest);
        engine.Cancel(slow);

        // ---- Add links ----
        var sheet = studio.OpenAddLinks("");
        await Task.Delay(400);
        sheet.TextForTest = $"{baseUrl}/aurora.jpg\nnot a link\nmagnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Orbit+OS";
        Check("Add links finds the links and the torrent, not the rest", sheet.LinksForTest == 2 && sheet.MainTextForTest == "Download 2", $"{sheet.LinksForTest} '{sheet.MainTextForTest}'");
        await StudioShot("studio-add-links", sheet);
        sheet.TextForTest = $"{baseUrl}/aurora.jpg";
        sheet.PressMainForTest();
        await WaitFor(() => engine.Items.Any(i => i.Url.EndsWith("/aurora.jpg", StringComparison.Ordinal) && i.State == DownloadState.Completed), 8000);
        Check("a link added there downloads", engine.Items.Any(i => i.Url.EndsWith("/aurora.jpg", StringComparison.Ordinal) && i.State == DownloadState.Completed));

        // ---- A torrent: its sheet, then a peer on this computer ----
        var root = Path.Combine(outDir, "torrent-test");
        Directory.CreateDirectory(root);
        var data = Path.Combine(root, "seed");
        var album = Path.Combine(data, "Harbour Sessions");
        Directory.CreateDirectory(album);
        var rnd = new Random(3);
        foreach (var (file, size) in new[] { ("01 Morning tide.flac", 900_000), ("02 Ferry terminal.flac", 1_100_000), ("cover.jpg", 60_000) })
        {
            var bytes = new byte[size];
            rnd.NextBytes(bytes);
            File.WriteAllBytes(Path.Combine(album, file), bytes);
        }
        var torrentFile = Path.Combine(root, "Harbour Sessions.torrent");
        File.WriteAllBytes(torrentFile, (await new TorrentCreator { PieceLength = 32 * 1024 }.CreateAsync(new TorrentFileSource(album))).Encode());
        var seedPort = FreePort();
        using var seeder = new ClientEngine(new EngineSettingsBuilder
        {
            CacheDirectory = Path.Combine(root, "seed-cache"), AllowPortForwarding = false, AllowLocalPeerDiscovery = false, AutoSaveLoadDhtCache = false, DhtEndPoint = null,
            ListenEndPoints = new Dictionary<string, IPEndPoint> { ["ipv4"] = new IPEndPoint(IPAddress.Loopback, seedPort) },
        }.ToSettings());
        var seed = await seeder.AddAsync(torrentFile, data, new TorrentSettingsBuilder { AllowDht = false, AllowPeerExchange = false }.ToSettings());
        await seed.HashCheckAsync(autoStart: true);
        await WaitFor(() => seed.State == TorrentState.Seeding, 10000);
        Check("(the other side has the whole album)", seed.State == TorrentState.Seeding, seed.State.ToString());

        var add = studio.OpenTorrent(engine, torrentFile);
        await WaitFor(() => add.ReadForTest, 8000);
        Check("the Add torrent sheet reads the torrent", add.ReadForTest && add.SubForTest.Contains("chosen of"), add.SubForTest);
        add.ChooseForTest("cover.jpg", false);
        Check("leaving a file out changes the size", add.SubForTest.StartsWith("1.9 MB chosen", StringComparison.Ordinal) || add.SubForTest.Contains("chosen of 2.0 MB"), add.SubForTest);
        await StudioShot("studio-add-torrent", add);
        add.PressMainForTest();
        var torrent = engine.Items.FirstOrDefault(i => i.Torrent is not null && i.FileName == "Harbour Sessions");
        Check("the torrent is on the list", torrent is not null);
        if (torrent is not null)
        {
            await WaitFor(() => torrent.Torrent!.Manager is not null, 8000);
            if (torrent.Torrent!.Manager is { } m) await m.AddPeerAsync(new PeerInfo(new Uri($"ipv4://127.0.0.1:{seedPort}")));
            await WaitFor(() => torrent.State == DownloadState.Downloading && torrent.Downloaded > 0, 15000);
            studio.SelectForTest(torrent.Id);
            await Task.Delay(300);
            await WaitFor(() => torrent.State == DownloadState.Completed, 30000);
            Check("it downloads from the peer", torrent.State == DownloadState.Completed, $"{torrent.State} {torrent.Downloaded}/{torrent.Total} {torrent.Error}");
            var folder = Path.Combine(torrent.Folder, "Harbour Sessions");
            Check("the chosen files are saved, the other is not", File.Exists(Path.Combine(folder, "01 Morning tide.flac")) && File.ReadAllBytes(Path.Combine(folder, "02 Ferry terminal.flac")).Length == 1_100_000
                && !(File.Exists(Path.Combine(folder, "cover.jpg")) && new FileInfo(Path.Combine(folder, "cover.jpg")).Length == 60_000));
            Check("then it shares", torrent.Torrent.Sharing);
            studio.NavForTest = "k:torrent";
            await Task.Delay(700);
            Check("Torrents lists it", studio.ShownForTest.Contains(torrent.Id));
            var t = studio.DetailsTextForTest;
            Check("its details show peers, sharing and its files", t.Contains("Peers") && t.Contains("Sharing") && t.Contains("Files") && t.Contains("2 of 3 chosen"), t.Length > 400 ? t[..400] : t);
            await StudioShot("studio-torrent", studio);
            engine.StopSharing(torrent);
            Check("Stop sharing stops it", !torrent.Torrent.Sharing);
            studio.NavForTest = "all";
        }
        await seeder.StopAllAsync();

        // ---- The flyout's way to the window, and the browser panel's ----
        studio.Close();
        await WaitFor(() => MainWindow.StudioForTest is null, 3000);
        MainWindow.ShowTrayWindowForTest();
        await Task.Delay(500);
        if (MainWindow.TrayWindowForTest is TrayDownloadsWindow fly)
        {
            var words = Words(fly);
            Check("the flyout offers the Downloads window and the browser", words.Contains("Downloads window") && words.Contains("Browser") && !words.Contains("Open Vireo"), string.Join(" | ", words.Take(30)));
            await StudioShot("studio-flyout", fly);
        }
        MainWindow.HideTrayWindowForTest();
        var button = await w.ShellQueryAsync<bool>("(() => { const b = [...document.querySelectorAll('button')].find(b => (b.getAttribute('aria-label') || '').startsWith('Open the Downloads window')); if (!b) return false; b.click(); return true; })()");
        if (!button)
        {
            w.RunCommand("downloads");
            await Task.Delay(800);
            button = await w.ShellQueryAsync<bool>("(() => { const b = [...document.querySelectorAll('button')].find(b => (b.getAttribute('aria-label') || '').startsWith('Open the Downloads window')); if (!b) return false; b.click(); return true; })()");
        }
        await WaitFor(() => MainWindow.StudioForTest is { IsVisible: true }, 4000);
        Check("the Downloads panel's button opens the window", button && MainWindow.StudioForTest is { IsVisible: true }, $"button {button}");
        MainWindow.StudioForTest?.Close();
        foreach (var old in engine.Items.ToList()) engine.Remove(old);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static List<string> Words(DependencyObject root)
    {
        var words = new List<string>();
        void Walk(DependencyObject d)
        {
            if (d is System.Windows.Controls.TextBlock tb && tb.Text.Length > 0) words.Add(tb.Text);
            if (d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
                for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return words;
    }
}
