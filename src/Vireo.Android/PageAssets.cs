using Android.Webkit;

namespace Vireo.Mobile;

/// <summary>
/// Vireo's own pages, served at https://vireo.test/ from the app package: the start page (the desktop's file, with a phone
/// stylesheet added), Downloads, Settings, Bookmarks and History, and their fonts. Nothing on the network is ever asked.
/// </summary>
public static class PageAssets
{
    public const string Host = "vireo.test";
    public const string Start = "https://" + Host + "/newtab.html";
    public const string DownloadsPage = "https://" + Host + "/downloads.html";
    public const string SettingsPage = "https://" + Host + "/settings.html";
    public const string BookmarksPage = "https://" + Host + "/library.html#bookmarks";
    public const string HistoryPage = "https://" + Host + "/library.html#history";
    public const string Welcome = "https://" + Host + "/welcome-phone.html";

    private static readonly Dictionary<string, byte[]> s_cache = new(StringComparer.Ordinal);

    public static WebResourceResponse Serve(Android.Net.Uri uri)
    {
        var path = (uri.Path ?? "/").TrimStart('/');
        if (path.Length == 0) path = "newtab.html";
        if (path.Contains("..")) return NotFound();
        byte[]? body;
        lock (s_cache)
        {
            if (!s_cache.TryGetValue(path, out body))
            {
                body = Read("web/" + path);
                if (body is not null && path == "newtab.html") body = ForPhone(body);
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

    /// <summary>The desktop start page with the phone stylesheet on top, and without the keyboard popping up on its own.</summary>
    private static byte[] ForPhone(byte[] html)
    {
        var text = System.Text.Encoding.UTF8.GetString(html)
            .Replace("</head>", "<link rel=\"stylesheet\" href=\"phone.css\">\n</head>")
            .Replace(" autofocus ", " ");
        return System.Text.Encoding.UTF8.GetBytes(text);
    }

    private static byte[]? Read(string name)
    {
        try
        {
            using var s = VireoApp.Instance.Assets!.Open(name);
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }
        catch { return null; }
    }

    private static WebResourceResponse NotFound() =>
        new("text/plain", "utf-8", 404, "Not Found", new Dictionary<string, string>(), new MemoryStream([]));
}
