using System.Net.Http;
using Android.Webkit;

namespace Spectra.Mobile;

/// <summary>
/// PDFs in Spectra (Android's web engine cannot show them): a small reader built on pdf.js, served at https://pdf.spectra.test/.
/// That host is not Spectra's own (only spectra.test may talk to Spectra), and the document's own scripts never run. The reader asks
/// for the file at /get on its own host (so no other site's rules get in the way): a web PDF is fetched with the page's
/// cookies, a file from another app is read through Android. /save hands a web PDF to Spectra's downloader.
/// </summary>
public static class PdfViewer
{
    public const string Host = "pdf.spectra.test";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>The reader's address for a PDF (a web address, or "local:(id)" for a file from another app).</summary>
    public static string For(string src, string? name = null) =>
        $"https://{Host}/view.html#src={Uri.EscapeDataString(src)}&look={(Ui.P.Light ? "light" : "dark")}" + (name is null ? "" : "&name=" + Uri.EscapeDataString(name));

    /// <summary>A download that is really a PDF to read: shown here instead (an explicit "attachment" still downloads).</summary>
    public static bool IsReadable(string url, string? mime, string? disposition)
    {
        if (disposition?.TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase) == true) return false;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return false;
        return mime?.StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase) == true
            || (string.IsNullOrEmpty(mime) || mime == "application/octet-stream") && url.Split('?', '#')[0].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public static WebResourceResponse Serve(BrowserActivity owner, Tab tab, Android.Net.Uri uri, bool mainFrame)
    {
        var path = (uri.Path ?? "/").TrimStart('/');
        var src = uri.GetQueryParameter("u") ?? "";
        // The file and Save answer only the reader's own requests from inside its page (never a page that navigates here).
        var fromReader = !mainFrame && Sites.HostOf(tab.Top) == Host;
        switch (path)
        {
            case "" or "view.html": return Asset("web/pdf/view.html", "text/html");
            case "pdf.min.mjs": return Asset("web/pdf/pdf.min.mjs", "text/javascript");
            case "pdf.worker.min.mjs": return Asset("web/pdf/pdf.worker.min.mjs", "text/javascript");
            case "get" when fromReader:
                if (src.StartsWith("local:", StringComparison.Ordinal)) return LocalFiles.ServeId(owner, src[6..], "application/pdf");
                if (!src.StartsWith("http", StringComparison.OrdinalIgnoreCase)) break;
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, src);
                    req.Headers.UserAgent.ParseAdd(tab.View?.Settings?.UserAgentString ?? "Mozilla/5.0");
                    if (CookieManager.Instance?.GetCookie(src) is { Length: > 0 } cookie) req.Headers.TryAddWithoutValidation("Cookie", cookie);
                    var res = Http.Send(req, HttpCompletionOption.ResponseHeadersRead);
                    if (!res.IsSuccessStatusCode) break;
                    return new WebResourceResponse("application/pdf", null, 200, "OK", new Dictionary<string, string> { ["Cache-Control"] = "no-store" }, res.Content.ReadAsStream());
                }
                catch (Exception e) { Crash.Log("opening a PDF", e); break; }
            case "save" when fromReader && src.StartsWith("http", StringComparison.OrdinalIgnoreCase):
                owner.RunOnUiThread(() => owner.StartDownload(tab, src, tab.View?.Settings?.UserAgentString, "attachment", "application/pdf"));
                return new WebResourceResponse("text/plain", null, 204, "No Content", new Dictionary<string, string>(), new MemoryStream());
        }
        return new WebResourceResponse("text/plain", "utf-8", 404, "Not found", new Dictionary<string, string>(), new MemoryStream());
    }

    private static WebResourceResponse Asset(string name, string type)
    {
        try
        {
            var stream = SpectraApp.Instance.Assets!.Open(name);
            return new WebResourceResponse(type, type.StartsWith("text/html") ? "utf-8" : null, 200, "OK", new Dictionary<string, string>
            {
                ["Cache-Control"] = "max-age=86400",
                // Its own files only: no script from anywhere else, nothing sent anywhere but here.
                ["Content-Security-Policy"] = "default-src 'self' blob: data:; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; worker-src 'self' blob:; connect-src 'self'; img-src 'self' blob: data:",
            }, stream);
        }
        catch { return new WebResourceResponse("text/plain", "utf-8", 404, "Not found", new Dictionary<string, string>(), new MemoryStream()); }
    }
}
