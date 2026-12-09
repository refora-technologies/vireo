using System.IO;
using Vireo.Downloads;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The downloads list's every kind of row, for the eye (VIREO_STEPS=dllook): two running, one paused that was stopped
    /// when Vireo closed (the note with Resume all), one failed, finished ones today, one moved since, older days. Pictures
    /// of the browser's panel, its menus, and the tray window with the same downloads.
    /// </summary>
    private async Task RunDownloadsLookAsync()
    {
        var folder = Path.Combine(outDir, "dllook-files");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        w.Settings.DownloadFolder = folder;
        w.Settings.Commit();
        foreach (var old in w.Downloads.Items.ToList()) w.Downloads.Remove(old);
        var e = w.Downloads;
        DownloadItem Add(string path, string name) => e.Add(new DownloadRequest(baseUrl + path, name));

        // Finished ones first (they finish at once), then their days and states are set as a few days' use would leave them.
        var iso = Add("/generated/5900000.bin", "linux-desktop-24.04-amd64.iso");
        var shots = Add("/generated/2200000.bin", "screenshots-november.zip");
        var notes = Add("/generated/4000.bin", "meeting-notes.txt");
        var msi = Add("/generated/1200000.bin", "setup-tool-4.2.1.msi");
        var wav = Add("/generated/4870000.bin", "field-recording-03.wav");
        var pdf = Add("/generated/2400000.bin", "Annual report 2026 - final version for the board meeting (signed).pdf");
        await WaitFor(() => new[] { iso, shots, notes, msi, wav, pdf }.All(i => i.State == DownloadState.Completed), 30000);
        iso.CompletedAt = DateTime.Today.AddDays(-2).AddHours(20.8);
        shots.CompletedAt = DateTime.Today.AddDays(-1).AddHours(21.3);
        notes.CompletedAt = DateTime.Today.AddDays(-1).AddHours(16);
        File.Delete(notes.FinalPath);
        notes.State = DownloadState.Failed;
        notes.Error = DownloadEngine.MissingFile;

        var failed = Add("/no-such-file/installer-x64.exe", "installer-x64.exe");
        var paused = Add("/generated/200000000.bin?throttle=2000", "dataset-full-export.csv.gz");
        await Task.Delay(1500);
        e.Pause(paused);
        await WaitFor(() => paused.State == DownloadState.Paused, 5000);
        paused.StoppedByClose = true; // as if Vireo had closed while it ran
        var video = Add("/generated/150000000.bin?throttle=1500", "Lecture 8 - Signals and systems.mp4");
        var zip = Add("/generated/600000000.bin?throttle=3500", "Holiday photos 2026.zip");
        await WaitFor(() => failed.State == DownloadState.Failed, 15000);

        w.ShowDownloads();
        await Task.Delay(5000); // a few seconds of speeds for the graph
        await Shot("dl-panel");
        Check("the panel shows every row, Now first", (await w.ShellQueryAsync<int>("document.querySelectorAll('.sp-card .dl-row').length")) == 10,
            (await w.ShellQueryAsync<string>("[...document.querySelectorAll('.sp-card .dl-row')].map(r => r.className).join(', ')")) ?? "");
        Check("the time left sits apart at the right end", !string.IsNullOrEmpty(await w.ShellQueryAsync<string>("document.querySelector('.sp-card .dl-row.live .dl-right')?.textContent || ''")), "");
        Check("the restart note offers Resume all", (await w.ShellQueryAsync<string>("document.querySelector('.dl-note-title')?.textContent || ''")) == "1 download was stopped", "");

        // Typing a link: the field changes quietly.
        await w.ShellQueryAsync<bool>("(() => { document.querySelector('.sp-card .dl-input').focus(); return true; })()");
        await Task.Delay(400);
        await Shot("dl-panel-typing");
        await w.ShellQueryAsync<bool>("(() => { document.activeElement?.blur(); return true; })()");

        // The list's menu, then a finished file's own.
        await w.ShellQueryAsync<bool>("(() => { document.querySelector('.sp-acts .dl-ib').click(); return true; })()");
        await Task.Delay(600);
        await Shot("dl-panel-menu");
        w.HideMenu();
        await Task.Delay(300);
        await w.ShellQueryAsync<bool>("(() => { const r = document.querySelector('.sp-card .dl-row.done'); const b = r.getBoundingClientRect(); r.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, clientX: b.left + 80, clientY: b.top + 40 })); return true; })()");
        await Task.Delay(600);
        await Shot("dl-panel-context");
        w.HideMenu();

        // The tray window, with the same downloads.
        if (MainWindow.ShowTrayDownloadsForTest() is { } tray)
        {
            await Task.Delay(1500);
            SavePicture(tray, "dl-tray.png");
            // Another look while it is open: it is made again in the new colours (it kept the old ones before).
            var was = ((System.Windows.Media.SolidColorBrush)tray.Background).Color;
            var light = App.LightLook;
            App.ChangeLook(light ? "dark" : "light", App.WindowsTheme ? "windows" : "vireo");
            await Task.Delay(1200);
            var again = MainWindow.ShowTrayDownloadsForTest();
            await Task.Delay(1200);
            var now = again?.Background is System.Windows.Media.SolidColorBrush b ? b.Color : was;
            Check("the tray window takes a new look at once", again is not null && again != tray && now != was, $"{was} -> {now}");
            if (again is not null) SavePicture(again, "dl-tray-other-look.png");
            App.ChangeLook(light ? "light" : "dark", App.WindowsTheme ? "windows" : "vireo");
            await Task.Delay(800);
            MainWindow.ShowTrayDownloadsForTest()?.Hide();
        }

        foreach (var i in e.Items.Where(i => i.IsActive || i.State == DownloadState.Paused).ToList()) e.Cancel(i);
    }
}
