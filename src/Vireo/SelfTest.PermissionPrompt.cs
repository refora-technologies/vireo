using System.IO;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// A site asking for something it has no answer for (here: a second download started by the page on its own) gets
    /// Vireo's own card under the address field, not the engine's box; Allow lets it go on and is remembered for the site.
    /// </summary>
    private async Task RunPermissionPromptStepsAsync()
    {
        var folder = Path.Combine(outDir, "perm-downloads");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var keptFolder = w.Settings.DownloadFolder;
        w.Settings.DownloadFolder = folder;
        w.Settings.Commit();
        using var site = new PageSite();
        site.Html("/two.html", "<!doctype html><title>Two files</title><button id=go style='width:220px;height:60px'>Get both</button>" +
            "<script>go.onclick = () => { const r = Date.now(); const get = n => { const a = document.createElement('a'); a.href = '/files/' + n + '?r=' + r; a.download = r + '-' + n; document.body.append(a); a.click(); };" +
            " get('one.zip'); setTimeout(() => get('two.zip'), 700); };</script>")
            .Add("/files/one.zip", "application/zip", new byte[3000]).Add("/files/two.zip", "application/zip", new byte[3000]);
        MainWindow.PermissionCardForTest = true;
        var before = w.Downloads.Items.Count;
        var tab = await w.OpenTabAsync(site.Base + "/two.html");
        try
        {
            await WaitFor(() => !tab.IsLoading && tab.Title == "Two files");
            await Task.Delay(500);
            await RealClickAsync(tab, "#go");
            await WaitFor(() => w.PermissionCardHostForTest is not null, 8000);
            Check("a site starting a second download is asked about in Vireo's own card", w.PermissionCardHostForTest is { } h && h.StartsWith("127.0.0.1"), w.PermissionCardHostForTest ?? "no card");
            await Shot("45-permission-card");
            w.AnswerPermissionCardForTest(allow: true);
            await WaitFor(() => w.Downloads.Items.Count >= before + 2, 10000);
            Check("Allow lets the second download go on", w.Downloads.Items.Count >= before + 2, $"{w.Downloads.Items.Count - before} downloads");
            // The next time on the same site: the answer is remembered (no card, and never the engine's own box).
            await RealClickAsync(tab, "#go");
            await WaitFor(() => w.Downloads.Items.Count >= before + 3, 8000);
            await Task.Delay(1500);
            await Shot("46-permission-second-time");
            Check("the answer is remembered for the site (not asked again)", w.PermissionCardHostForTest is null && MainWindow.PermissionRequestsForTest.Count == 1 && w.Downloads.Items.Count >= before + 3, $"card {w.PermissionCardHostForTest ?? "none"}, {w.Downloads.Items.Count - before} downloads; requests: {string.Join(", ", MainWindow.PermissionRequestsForTest)}; files {string.Join(", ", w.Downloads.Items.Skip(before).Select(d => d.FileName))}");
        }
        finally
        {
            MainWindow.PermissionCardForTest = false;
            foreach (var d in w.Downloads.Items.Skip(before).ToList()) w.Downloads.Remove(d);
            w.Settings.DownloadFolder = keptFolder;
            w.Settings.Commit();
            await w.CloseTabAsync(tab, remember: false);
        }
    }
}
