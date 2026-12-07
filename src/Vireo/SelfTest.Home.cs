using System.IO;
using Vireo.Downloads;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>The start page: it shows live numbers, and its field, in Download mode, saves a stream someone pastes.</summary>
    private async Task RunHomeStepsAsync()
    {
        var folder = Path.Combine(outDir, "home-downloads");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        w.Settings.DownloadFolder = folder;
        w.Settings.Commit();
        foreach (var old in w.Downloads.Items.ToList()) w.Downloads.Remove(old);

        var tab = await w.OpenTabAsync(null);
        for (var i = 0; i < 40 && await w.EvalAsync(tab, "!!document.getElementById('modeDl')") != "true"; i++) await Task.Delay(200);
        await Task.Delay(1500);
        var placeholder = await w.EvalAsync(tab, "document.getElementById('q').placeholder + ' | ' + document.getElementById('week').textContent");
        Check("the start page gets its live numbers", placeholder.Contains("Search with Google") && (placeholder.Contains("ads and trackers") || placeholder.Contains("asleep")), placeholder);
        Check("it shows no downloads list", await w.EvalAsync(tab, "!document.getElementById('dls') && !document.getElementById('paste')") == "true");

        // The mask at the top right (as on the phone) opens a private window.
        var before = MainWindow.EveryWindow.Count(x => x.IsPrivate);
        Check("the start page has the private mask at the top right", await w.EvalAsync(tab, "(() => { const b = document.getElementById('priv'), r = b.getBoundingClientRect(); return !b.hidden && r.right > innerWidth - 40 && r.top < 40; })()") == "true");
        await w.EvalAsync(tab, "document.getElementById('priv').click()");
        await WaitFor(() => MainWindow.EveryWindow.Count(x => x.IsPrivate) > before, 5000);
        var priv = MainWindow.EveryWindow.FirstOrDefault(x => x.IsPrivate);
        Check("and it opens a private window", priv is not null, $"{before} private before");
        if (priv is not null)
        {
            var ptab = priv.AllTabs.FirstOrDefault();
            if (ptab is not null)
            {
                for (var i = 0; i < 40 && await priv.EvalAsync(ptab, "!!document.getElementById('priv')") != "true"; i++) await Task.Delay(200);
                Check("which has no mask of its own", await priv.EvalAsync(ptab, "document.getElementById('priv').hidden") == "true");
            }
            priv.Close();
            await Task.Delay(500);
        }
        await w.ActivateAsync(tab);

        // A link typed in Search mode offers to download it; Download mode takes it straight.
        await w.EvalAsync(tab, $"const q = document.getElementById('q'); q.value = '{baseUrl}/hls/720/index.m3u8'; q.dispatchEvent(new Event('input'))");
        Check("a link typed in the search field offers \"Download this link\"", (await w.EvalAsync(tab, "document.querySelector('.sugg') ? document.querySelector('.sugg').textContent : ''")).Contains("Download this link"));
        await w.EvalAsync(tab, $"document.getElementById('modeDl').click(); document.getElementById('q').value = '{baseUrl}/hls/720/index.m3u8'; document.getElementById('search').requestSubmit()");
        string result = "";
        for (var i = 0; i < 60 && !result.Contains("Downloading") && !result.Contains("not"); i++) { await Task.Delay(250); result = await w.EvalAsync(tab, "document.getElementById('result').textContent"); }
        Check("in Download mode a pasted stream link starts downloading", result.Contains("Downloading"), result);
        var d = await Finish(i => i.Stream is not null, 60000);
        Check("and is saved as one video file", d is { State: DownloadState.Completed } && d.FileName.EndsWith(".mp4"), $"{d?.State} {d?.FileName} {d?.Error}");
        await Task.Delay(800);
        await Shot("41-start-page-live");

        await w.EvalAsync(tab, "document.getElementById('q').value = 'not a link at all'; document.getElementById('search').requestSubmit()");
        await Task.Delay(500);
        Check("something that is not a link gets a clear answer", (await w.EvalAsync(tab, "document.getElementById('result').textContent")).Contains("not a link"));
        await w.EvalAsync(tab, "document.getElementById('modeSearch').click()");
        Check("and Search mode comes back", (await w.EvalAsync(tab, "document.getElementById('q').placeholder")).Contains("Search with"));

        // The downloads list: the newest at the top, also when the panel is opened later (not only while it is open).
        foreach (var name in new[] { "older.mp4", "newer.mp4" })
        {
            w.Downloads.Add(new Downloads.DownloadRequest(baseUrl + "/clip.mp4", name));
            await Task.Delay(1100); // a second apart, so "newest" is unambiguous
        }
        await WaitFor(() => w.Downloads.Items.Count(i => i.FileName.StartsWith("newer") || i.FileName.StartsWith("older")) == 2 && w.Downloads.Items.All(i => i.State is not (Downloads.DownloadState.Downloading or Downloads.DownloadState.Queued)), 30000);
        w.ShowDownloads();
        await Task.Delay(900);
        var keys = await w.ShellQueryAsync<string[]>("[...document.querySelectorAll('.sp-card .dl-row')].map(r => r.dataset.key)") ?? [];
        var shown = keys.Select(k => w.Downloads.Items.FirstOrDefault(i => i.Id == k)).OfType<Downloads.DownloadItem>().ToList();
        var newestFirst = w.Downloads.Items.Where(i => i.Parent is null).OrderByDescending(i => i.CreatedAt).ToList();
        Check("the downloads list shows the newest at the top", shown.Count >= 2 && shown.SequenceEqual(newestFirst),
            string.Join(" | ", shown.Take(3).Select(i => $"{i.FileName} {i.CreatedAt:HH:mm:ss}")));
        w.CloseDrawer();
    }
}
