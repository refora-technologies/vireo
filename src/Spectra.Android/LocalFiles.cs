using System.Collections.Concurrent;
using Android.Content;
using Android.Provider;
using Android.Webkit;

namespace Spectra.Mobile;

/// <summary>
/// Files another app asks Spectra to open ("Open with": a page, text, a picture, a video, a sound). Tabs never read
/// content:// themselves (a web page must not reach into other apps' files), so each opened file is served at an address
/// of its own, https://files.spectra.test/(id)/(name), read through Android only for that file. That host is not Spectra's own
/// (only spectra.test itself may talk to Spectra), so an opened page gets no more say than any web page.
/// </summary>
public static class LocalFiles
{
    public const string Host = "files.spectra.test";
    private static readonly ConcurrentDictionary<string, (Android.Net.Uri Uri, string Mime)> s_open = new();

    /// <summary>The address a tab opens for a file handed over by another app.</summary>
    public static string Add(Context context, Android.Net.Uri uri, string? type)
    {
        var mime = type is { Length: > 0 } && type != "*/*" ? type : context.ContentResolver?.GetType(uri) ?? "application/octet-stream";
        if (mime is "text/markdown" or "text/x-markdown" or "application/json" or "text/csv") mime = "text/plain"; // shown as text, never saved
        var name = "file";
        try
        {
            using var c = context.ContentResolver?.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (c is not null && c.MoveToFirst() && c.GetString(0) is { Length: > 0 } n) name = n;
        }
        catch { /* no name: "file" */ }
        var id = Guid.NewGuid().ToString("N")[..16];
        s_open[id] = (uri, mime);
        // A PDF: in Spectra's reader (Android's engine cannot show one).
        if (mime == "application/pdf") return PdfViewer.For("local:" + id, name);
        return $"https://{Host}/{id}/{Uri.EscapeDataString(name)}";
    }

    /// <summary>An opened file by its id (for the PDF reader), or a "gone" note.</summary>
    public static WebResourceResponse ServeId(Context context, string id, string mime)
    {
        if (s_open.TryGetValue(id, out var file))
        {
            try
            {
                if (context.ContentResolver?.OpenInputStream(file.Uri) is { } stream)
                    return new WebResourceResponse(mime, null, 200, "OK", new Dictionary<string, string> { ["Cache-Control"] = "no-store" }, stream);
            }
            catch { /* the other app took its permission back */ }
        }
        return new WebResourceResponse("text/plain", "utf-8", 404, "Not found", new Dictionary<string, string>(), new MemoryStream());
    }

    /// <summary>The file for an address made by <see cref="Add"/> (on the engine's thread), or a short note when it is gone.</summary>
    public static WebResourceResponse Serve(Context context, Android.Net.Uri url)
    {
        var id = url.PathSegments is { Count: > 0 } segments ? segments[0] : "";
        if (s_open.TryGetValue(id, out var file))
        {
            try
            {
                if (context.ContentResolver?.OpenInputStream(file.Uri) is { } stream)
                {
                    var r = new WebResourceResponse(file.Mime, file.Mime.StartsWith("text/", StringComparison.Ordinal) ? "utf-8" : null, stream);
                    r.ResponseHeaders = new Dictionary<string, string> { ["Cache-Control"] = "no-store" };
                    return r;
                }
            }
            catch { /* the other app took its permission back */ }
        }
        const string gone = "<!doctype html><meta name=viewport content='width=device-width'><title>File closed</title>"
            + "<body style='font:16px/1.5 sans-serif;padding:24px;color:#555'>This file is no longer open. Open it again from the app it came from.</body>";
        return new WebResourceResponse("text/html", "utf-8", 404, "Not found", null, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(gone)));
    }
}
