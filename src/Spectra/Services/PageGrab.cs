using System.Text.Json;
using System.Text.RegularExpressions;
using Spectra.Downloads;
using Spectra.Media;
using Spectra.Models;

namespace Spectra.Services;

/// <summary>
/// The Page Grabber's collection, shared by the phone and the desktop: everything a page offers to download (links to
/// files, pictures at their biggest, video and sound, with what Spectra found playing), each with what its preview needs.
/// Plain page links are left out, small pictures (icons, logos) are marked to be hidden, nameless pictures are named.
/// </summary>
public static partial class PageGrab
{
    /// <summary>Run in the page: its links, pictures (with their real size), media, and its own preview picture.</summary>
    public const string Script = """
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

    /// <summary>One thing offered, with what its preview needs (a picture's size, a video's quality, size, length and poster).</summary>
    public sealed record Row(GrabbedItem Item, int W, int H, string? Label, long? Size, string? Poster, string? Duration, bool Small);

    private static readonly HashSet<string> PageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "html", "htm", "xhtml", "php", "asp", "aspx", "jsp", "cgi", "js", "mjs", "css", "json", "xml", "map", "woff", "woff2", "ttf", "otf" };

    [GeneratedRegex("^[A-Za-z0-9]{1,5}$")]
    private static partial Regex RealExtension();

    /// <summary>The list: what Spectra found playing first, then the page's files, the biggest pictures first.</summary>
    public static List<Row> Collect(IEnumerable<DetectedMedia> found, string json, string pageTitle, string pageUrl)
    {
        var list = new List<Row>();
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

        foreach (var m in found.Where(m => m.Status == MediaStatus.Ready))
        {
            var best = m.Choices.FirstOrDefault(c => !c.AudioOnly) ?? m.Choices.FirstOrDefault();
            if (best is null || !seen.Add(best.Url)) continue;
            var title = string.IsNullOrWhiteSpace(m.Title) ? pageTitle : m.Title;
            var ext = m.Kind == MediaKind.File ? m.Container : "mp4";
            var item = new GrabbedItem { Url = best.Url, FileName = $"{FileNaming.Sanitize(title)}.{ext}", Title = title, Extension = ext, Category = GrabCategory.Media, StreamMedia = m, IsSelected = true };
            var length = m.DurationSec is { } d && d > 0 ? TimeSpan.FromSeconds(d).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : null;
            list.Add(new Row(item, 0, 0, best.Label, best.SizeBytes, poster, length, false));
        }
        if (doc is null || !doc.RootElement.TryGetProperty("items", out var items)) { doc?.Dispose(); return list; }
        using (doc)
        {
            var pictures = 0;
            var host = Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) ? page.Host.Replace("www.", "") : "page";
            foreach (var el in items.EnumerateArray())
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
                    // A real extension only: "St._Louis" is a page title, not a file.
                    if (dot >= 0 && RealExtension().IsMatch(raw[(dot + 1)..])) { ext = raw[(dot + 1)..].ToLowerInvariant(); name = Uri.UnescapeDataString(raw); }
                }
                catch { }
                var category = GrabbedItem.ClassifyExtension(ext);
                if (category == GrabCategory.Other) category = tag is "img" ? GrabCategory.Images : tag is "video" or "audio" ? GrabCategory.Media : category;
                // Links are kept only when they lead to a file of a known kind (a plain page link is not a download).
                if (category == GrabCategory.Other && (tag == "a" || ext.Length == 0 || PageExtensions.Contains(ext))) continue;
                if (category == GrabCategory.Images) pictures++;
                if (string.IsNullOrWhiteSpace(name))
                {
                    // Named after its description, or the site and its place (the server's type adds the extension).
                    name = !string.IsNullOrWhiteSpace(title) ? FileNaming.Sanitize(title) : category == GrabCategory.Images ? $"{host} picture {pictures}" : $"{host} file";
                    if (ext.Length > 0) name += "." + ext;
                }
                var small = category == GrabCategory.Images && (ext is "ico" || (w > 0 && Math.Max(w, h) < 120) || url.Contains("favicon", StringComparison.OrdinalIgnoreCase));
                var item = new GrabbedItem { Url = url, FileName = name, Title = title, Extension = ext, Category = category, IsSelected = category is GrabCategory.Media or GrabCategory.Documents or GrabCategory.Archives };
                list.Add(new Row(item, w, h, null, null, category == GrabCategory.Media ? poster : null, null, small));
            }
        }
        return [.. list.Where(r => r.Item.Category != GrabCategory.Images), .. list.Where(r => r.Item.Category == GrabCategory.Images).OrderByDescending(r => (long)r.W * Math.Max(1, r.H))];
    }

    /// <summary>What the grabber page is sent.</summary>
    public static object Data(IReadOnlyList<Row> rows, string page) => new
    {
        t = "grab", page,
        items = rows.Select(r => new
        {
            url = r.Item.Url, name = r.Item.FileName, ext = r.Item.Extension,
            kind = r.Item.Category switch { GrabCategory.Media => "media", GrabCategory.Images => "image", GrabCategory.Documents => "doc", GrabCategory.Archives => "archive", _ => "other" },
            on = r.Item.IsSelected && !r.Small, w = r.W, h = r.H, label = r.Label ?? "", size = r.Size ?? 0, poster = r.Poster ?? "", duration = r.Duration ?? "", small = r.Small,
            host = Uri.TryCreate(r.Item.Url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "",
        }),
    };
}
