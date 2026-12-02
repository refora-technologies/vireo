using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Spectra.Downloads;
using Spectra.Services;

namespace Spectra;

/// <summary>Keeping a page: as a PDF (the engine writes it, no print dialog), or as a picture of all of it.</summary>
public partial class MainWindow
{
    private string KeepFolder => Directory.Exists(_settings.DownloadFolder) ? _settings.DownloadFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    private string? AskWhereToKeep(string title, string name, string filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = title, FileName = name, Filter = filter, InitialDirectory = KeepFolder, AddExtension = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void Kept(string what, string path) =>
        ShowToast(what, Path.GetFileName(path), null, actions: [("Open", () => Format.Open(path)), ("Show in folder", () => Format.ShowInFolder(path))]);

    /// <summary>The page as a PDF, with its backgrounds, named after its title.</summary>
    internal async Task<bool> SaveAsPdfAsync(string? to = null)
    {
        if (Active is not { View.CoreWebView2: { } core } tab) return false;
        var path = to ?? AskWhereToKeep("Save as PDF", FileNaming.Sanitize(PageName(tab) + ".pdf"), "PDF document|*.pdf");
        if (path is null) return false;
        var ok = false;
        try
        {
            var print = core.Environment.CreatePrintSettings();
            print.ShouldPrintBackgrounds = true;
            ok = await core.PrintToPdfAsync(path, print);
        }
        catch { /* the page went away, or the runtime cannot */ }
        if (ok) Kept("Saved as PDF", path);
        else ShowToast("The PDF could not be saved", PageName(tab), null, isError: true);
        return ok;
    }

    /// <summary>A picture of the whole page, top to bottom (up to 16,000 pixels tall), as PNG.</summary>
    internal async Task<bool> ScreenshotAsync(string? to = null)
    {
        if (Active is not { View.CoreWebView2: { } core } tab) return false;
        string? data = null;
        try
        {
            using var metrics = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}"));
            var size = metrics.RootElement.TryGetProperty("cssContentSize", out var c) ? c : metrics.RootElement.GetProperty("contentSize");
            var width = Math.Ceiling(size.GetProperty("width").GetDouble());
            var height = Math.Min(16000, Math.Ceiling(size.GetProperty("height").GetDouble()));
            var args = JsonSerializer.Serialize(new { format = "png", captureBeyondViewport = true, fromSurface = true, clip = new { x = 0, y = 0, width, height, scale = 1 } });
            using var shot = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", args));
            data = shot.RootElement.GetProperty("data").GetString();
        }
        catch { /* the page went away */ }
        if (string.IsNullOrEmpty(data)) { ShowToast("The screenshot could not be taken", PageName(tab), null, isError: true); return false; }
        var path = to ?? AskWhereToKeep("Save the screenshot", FileNaming.Sanitize(PageName(tab) + ".png"), "PNG picture|*.png");
        if (path is null) return false;
        try { await File.WriteAllBytesAsync(path, Convert.FromBase64String(data)); }
        catch (Exception e) { ShowToast("The screenshot could not be saved", e.Message, null, isError: true); return false; }
        Kept("Screenshot saved", path);
        return true;
    }

    private static string PageName(Models.BrowserTab tab) => tab.DisplayTitle is { Length: > 0 } t ? t : "page";

    private void OnMenuSavePdf(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; _ = SaveAsPdfAsync(); }
    private void OnMenuScreenshot(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; _ = ScreenshotAsync(); }
}
