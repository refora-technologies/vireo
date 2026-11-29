using System.Text.Json;
using Vireo.Downloads;
using Vireo.Media;
using Vireo.Models;

namespace Vireo.Mobile;

public sealed partial class BrowserActivity
{
    // The same collection as desktop's Page Grabber (MainWindow.Grabber.cs): links, pictures (the biggest a srcset offers,
    // with their real size), media, and the page's own preview picture (for a video's poster).
    private const string GrabScript = """
        (() => {
            try {
                const seen = new Set(); const results = [];
                const add = (url, name, tag, w, h) => {
                    if (!url || typeof url !== 'string') return;
                    try {
                        const u = new URL(url, document.baseURI).href;
                        if (!u.startsWith('http://') && !u.startsWith('https://')) return;
                        if (seen.has(u)) return; seen.add(u);
                        results.push({ url: u, title: (name || '').trim().replace(/[\r\n\t]+/g, ' ').slice(0, 100), tag: tag, w: w || 0, h: h || 0 });
                    } catch {}
                };
                for (const a of document.querySelectorAll('a[href]')) add(a.getAttribute('href'), a.textContent || a.title || a.getAttribute('download'), 'a');
                for (const img of document.querySelectorAll('img[src], img[data-src], img[srcset]')) {
                    const w = img.naturalWidth, h = img.naturalHeight;
                    add(img.currentSrc || img.src || img.getAttribute('data-src'), img.alt || img.title, 'img', w, h);
                    const sets = (img.getAttribute('srcset') || '').split(',').map(x => x.trim().split(/\s+/));
                    const best = sets.filter(x => x[0]).sort((a, b) => parseFloat(b[1] || '0') - parseFloat(a[1] || '0'))[0];
                    if (best) add(best[0], img.alt || img.title, 'img', parseFloat(best[1]) || w, 0);
                }
                for (const m of document.querySelectorAll('video, audio, source')) { add(m.src || m.getAttribute('src'), m.title, m.tagName.toLowerCase()); if (m.poster) add(m.poster, m.title, 'img'); }
                const og = document.querySelector('meta[property="og:image"], meta[name="twitter:image"]');
                return JSON.stringify({ items: results, poster: og ? new URL(og.content, document.baseURI).href : '' });
            } catch { return '{"items":[]}'; }
        })()
        """;

    private static readonly HashSet<string> PageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "html", "htm", "xhtml", "php", "asp", "aspx", "jsp", "cgi", "js", "mjs", "css", "json", "xml", "map", "woff", "woff2", "ttf", "otf" };

    /// <summary>One thing the grabber offers, with what its preview needs (a picture's size, a video's quality and poster).</summary>
    private sealed record GrabRow(GrabbedItem Item, int W, int H, string? Label, long? Size, string? Poster, string? Duration, bool Small);

    private Tab? _grabTab;
    private List<GrabRow> _grabRows = [];
    private GrabberOverlay? _grabber;

    /// <summary>Every picture, video, document and archive on the page, shown as itself (grabber.html); the ticked ones are downloaded.</summary>
    public void ShowGrabber()
    {
        if (_active is not { View: { } view } tab) return;
        view.EvaluateJavascript(GrabScript, new JsResult(json => RunOnUiThread(() =>
        {
            _grabTab = tab;
            _grabRows = Collect(tab, json);
            _grabber = new GrabberOverlay(this);
            _grabber.Show();
        })));
    }

    /// <summary>What the grabber page shows (asked for once it has loaded).</summary>
    public object GrabData() => new
    {
        t = "grab",
        page = _grabTab is { } t ? (t.Title.Length > 0 ? t.Title : Sites.Short(t.Url)) : "",
        items = _grabRows.Select(r => new
        {
            url = r.Item.Url, name = r.Item.FileName, ext = r.Item.Extension,
            kind = r.Item.Category switch { GrabCategory.Media => "media", GrabCategory.Images => "image", GrabCategory.Documents => "doc", GrabCategory.Archives => "archive", _ => "other" },
            on = r.Item.IsSelected && !r.Small, w = r.W, h = r.H, label = r.Label ?? "", size = r.Size ?? 0, poster = r.Poster ?? "", duration = r.Duration ?? "", small = r.Small,
            host = Uri.TryCreate(r.Item.Url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "",
        }),
    };

    /// <summary>The ticked ones (by their place in the list) are downloaded.</summary>
    public void GrabDownload(IEnumerable<int> picked)
    {
        if (_grabTab is not { } tab) return;
        var items = picked.Where(i => i >= 0 && i < _grabRows.Count).Select(i => _grabRows[i].Item).ToList();
        DownloadGrabbed(tab, items);
    }

    public void GrabClosed()
    {
        _grabber?.Remove();
        _grabber = null;
        _grabRows = [];
    }

    private static List<GrabRow> Collect(Tab tab, string json)
    {
        var list = new List<GrabRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? poster = null;
        JsonDocument? doc = null;
        try
        {
            // The engine gives the page's string back as a JSON string: read it twice.
            using var outer = JsonDocument.Parse(json);
            var inner = outer.RootElement.ValueKind == JsonValueKind.String ? outer.RootElement.GetString() ?? "{}" : json;
            doc = JsonDocument.Parse(inner);
            if (doc.RootElement.TryGetProperty("poster", out var p) && p.GetString() is { Length: > 0 } pp) poster = pp;
        }
        catch { doc = null; }

        // Streams and files Vireo found on the page come first, with their quality.
        foreach (var m in tab.Media.Snapshot().Where(m => m.Status == MediaStatus.Ready))
        {
            var best = m.Choices.FirstOrDefault(c => !c.AudioOnly) ?? m.Choices.FirstOrDefault();
            if (best is null || !seen.Add(best.Url)) continue;
            var title = string.IsNullOrWhiteSpace(m.Title) ? tab.Title : m.Title;
            var ext = m.Kind == MediaKind.File ? m.Container : "mp4";
            var item = new GrabbedItem { Url = best.Url, FileName = $"{FileNaming.Sanitize(title)}.{ext}", Title = title, Extension = ext, Category = GrabCategory.Media, StreamMedia = m, IsSelected = true };
            var length = m.DurationSec is { } d && d > 0 ? TimeSpan.FromSeconds(d).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : null;
            list.Add(new GrabRow(item, 0, 0, best.Label, best.SizeBytes, poster, length, false));
        }
        if (doc is null) return list;
        using (doc)
        {
            var pictures = 0;
            var host = Uri.TryCreate(tab.Url, UriKind.Absolute, out var page) ? page.Host.Replace("www.", "") : "page";
            foreach (var el in doc.RootElement.GetProperty("items").EnumerateArray())
            {
                var url = el.GetProperty("url").GetString();
                if (string.IsNullOrWhiteSpace(url) || !seen.Add(url)) continue;
                var title = el.GetProperty("title").GetString();
                var tag = el.GetProperty("tag").GetString();
                var w = el.TryGetProperty("w", out var ww) && ww.TryGetDouble(out var wd) ? (int)wd : 0;
                var h = el.TryGetProperty("h", out var hh) && hh.TryGetDouble(out var hd) ? (int)hd : 0;
                string ext = "", name = "";
                try
                {
                    var path = new Uri(url).AbsolutePath;
                    var raw = path[(path.LastIndexOf('/') + 1)..];
                    var dot = raw.LastIndexOf('.');
                    // A real extension only (letters and digits, up to 5): "St._Louis" is a page title, not a file.
                    if (dot >= 0 && System.Text.RegularExpressions.Regex.IsMatch(raw[(dot + 1)..], "^[A-Za-z0-9]{1,5}$")) { ext = raw[(dot + 1)..].ToLowerInvariant(); name = Uri.UnescapeDataString(raw); }
                }
                catch { }
                var category = GrabbedItem.ClassifyExtension(ext);
                if (category == GrabCategory.Other) category = tag is "img" ? GrabCategory.Images : tag is "video" or "audio" ? GrabCategory.Media : category;
                // Links are kept only when they lead to a file of a known kind (a plain page link is not a download).
                if (category == GrabCategory.Other && (tag == "a" || ext.Length == 0 || PageExtensions.Contains(ext))) continue;
                if (category == GrabCategory.Images) pictures++;
                if (string.IsNullOrWhiteSpace(name))
                {
                    // A picture with no name of its own: called after its description, or the site and its place on the page
                    // (the server's type adds the extension when it is saved).
                    name = !string.IsNullOrWhiteSpace(title) ? FileNaming.Sanitize(title) : category == GrabCategory.Images ? $"{host} picture {pictures}" : $"{host} file";
                    if (ext.Length > 0) name += "." + ext;
                }
                // Small pictures (icons, logos, buttons) are hidden unless asked for.
                var small = category == GrabCategory.Images && (ext is "ico" || (w > 0 && Math.Max(w, h) < 120) || url.Contains("favicon", StringComparison.OrdinalIgnoreCase));
                var item = new GrabbedItem { Url = url, FileName = name, Title = title, Extension = ext, Category = category, IsSelected = category is GrabCategory.Media or GrabCategory.Documents or GrabCategory.Archives };
                list.Add(new GrabRow(item, w, h, null, null, category == GrabCategory.Media ? poster : null, null, small));
            }
        }
        // Biggest pictures first: what a person comes for is rarely the smallest.
        return [.. list.Where(r => r.Item.Category != GrabCategory.Images), .. list.Where(r => r.Item.Category == GrabCategory.Images).OrderByDescending(r => (long)r.W * Math.Max(1, r.H))];
    }

    private void DownloadGrabbed(Tab tab, List<GrabbedItem> picked)
    {
        if (picked.Count == 0) return;
        AskNotificationsOnce();
        var engine = tab.Private ? App.PrivateEngine : App.Downloads;
        var referer = tab.Url.StartsWith("http") ? tab.Url : null;
        var agent = tab.View?.Settings.UserAgentString;
        foreach (var item in picked)
        {
            if (item.StreamMedia is { } m && m.Choices.FirstOrDefault(c => !c.AudioOnly) is { } best) { tab.Media.Start(m, best); continue; }
            engine.Add(new DownloadRequest(item.Url, item.FileName, referer, agent, Android.Webkit.CookieManager.Instance?.GetCookie(item.Url)));
        }
        BackgroundDownloads.Kick(this);
        Say(picked.Count == 1 ? $"Downloading {picked[0].FileName}" : $"Downloading {picked.Count} files");
    }

    private sealed class JsResult(Action<string> done) : Java.Lang.Object, Android.Webkit.IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value) => done(value?.ToString() ?? "{}");
    }
}
