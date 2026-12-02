using System.IO;
using Spectra.Services;

namespace Spectra;

internal sealed partial class SelfTest
{
    /// <summary>Keeping a page (PDF, screenshot) and opening a file from this computer by its Windows path.</summary>
    private async Task RunPageToolStepsAsync()
    {
        var page = await w.OpenTabAsync(baseUrl + "/pages/file.html");
        await WaitFor(() => !page.IsLoading && page.Title.Length > 0);

        var pdf = Path.Combine(outDir, "test-downloads", "page.pdf");
        var saved = await w.SaveAsPdfAsync(pdf);
        var head = saved && File.Exists(pdf) ? File.ReadAllBytes(pdf).Take(5).ToArray() : [];
        Check("Save as PDF writes a PDF", saved && head.Length == 5 && System.Text.Encoding.ASCII.GetString(head) == "%PDF-", $"{(File.Exists(pdf) ? new FileInfo(pdf).Length : 0)} bytes");

        var png = Path.Combine(outDir, "test-downloads", "page.png");
        var shot = await w.ScreenshotAsync(png);
        Check("a screenshot of the whole page is saved", shot && File.Exists(png) && new FileInfo(png).Length > 2000, $"{(File.Exists(png) ? new FileInfo(png).Length : 0)} bytes");

        // A file on this computer, given as a Windows path (as "Open with Spectra" does): it opens, never a search for it.
        var local = Path.Combine(outDir, "test-downloads", "local page.html");
        File.WriteAllText(local, "<!doctype html><title>A local page</title><p>From this computer.</p>");
        var target = UrlInput.Resolve(local);
        Check("a Windows path becomes a file address", target?.StartsWith("file:///", StringComparison.Ordinal) == true, target);
        var file = await w.OpenTabAsync(target);
        await WaitFor(() => !file.IsLoading && file.Title == "A local page");
        Check("a file from this computer opens", file.Title == "A local page", $"title='{file.Title}'");
        await Shot("37-local-file");
        await w.CloseTabAsync(file);
        await w.CloseTabAsync(page);
    }
}
