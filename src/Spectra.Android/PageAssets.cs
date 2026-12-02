using Android.Webkit;

namespace Spectra.Mobile;

/// <summary>
/// Spectra's own pages, served at https://spectra.test/ from the app package: the start page (the phone's own, home.html), Downloads, Settings, Bookmarks and History, and their fonts. Nothing on the network is ever asked.
/// </summary>
public static class PageAssets
{
    public const string Host = "spectra.test";
    public const string Start = "https://" + Host + "/newtab.html";
    public const string DownloadsPage = "https://" + Host + "/downloads.html";
    public const string SettingsPage = "https://" + Host + "/settings.html";
    public const string BookmarksPage = "https://" + Host + "/library.html#bookmarks";
    public const string HistoryPage = "https://" + Host + "/library.html#history";
    public const string Welcome = "https://" + Host + "/welcome-phone.html";
    public const string GrabberPage = "https://" + Host + "/grabber.html";

    private static readonly Dictionary<string, byte[]> s_cache = new(StringComparer.Ordinal);

    public static WebResourceResponse Serve(Android.Net.Uri uri)
    {
        var path = (uri.Path ?? "/").TrimStart('/');
        if (path.Length == 0) path = "newtab.html";
        if (path.Contains("..")) return NotFound();
        byte[]? body;
        // A shortcut's site icon, kept from a visit (or none: the start page then draws a plain globe).
        if (path.StartsWith("icon/", StringComparison.Ordinal))
            return SiteIcons.Read(path[5..]) is { } png ? new WebResourceResponse("image/png", null, 200, "OK", new Dictionary<string, string> { ["Cache-Control"] = "no-store" }, new MemoryStream(png)) : NotFound();
        // A tab's picture for the start page's "Jump back in" (thumb/<tab id>-<version>.jpg).
        if (path.StartsWith("thumb/", StringComparison.Ordinal))
        {
            var id = path[6..].Split('-', '.')[0];
            return int.TryParse(id, out var n) && SpectraApp.Instance.Activity?.Thumb(n) is { } jpg
                ? new WebResourceResponse("image/jpeg", null, 200, "OK", new Dictionary<string, string> { ["Cache-Control"] = "max-age=3600" }, new MemoryStream(jpg)) : NotFound();
        }
        lock (s_cache)
        {
            if (!s_cache.TryGetValue(path, out body))
            {
                // The phone's start page is its own (home.html), at the address desktop's has.
                body = Read("web/" + (path == "newtab.html" ? "home.html" : path));
                if (body is not null) s_cache[path] = body;
            }
        }
        if (body is null) return NotFound();
        var type = Path.GetExtension(path) switch
        {
            ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", ".svg" => "image/svg+xml",
            ".woff2" => "font/woff2", ".png" => "image/png", _ => "application/octet-stream",
        };
        var headers = new Dictionary<string, string>
        {
            ["Cache-Control"] = "no-store",
            ["Access-Control-Allow-Origin"] = "https://" + Host,
            ["Content-Security-Policy"] = "default-src 'self' data: blob:; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data: https:; connect-src 'self'",
        };
        return new WebResourceResponse(type, type.StartsWith("text") ? "utf-8" : null, 200, "OK", headers, new MemoryStream(body));
    }

    private static byte[]? Read(string name)
    {
        try
        {
            using var s = SpectraApp.Instance.Assets!.Open(name);
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }
        catch { return null; }
    }

    private static WebResourceResponse NotFound() =>
        new("text/plain", "utf-8", 404, "Not Found", new Dictionary<string, string>(), new MemoryStream([]));
}
