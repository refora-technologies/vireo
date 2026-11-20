using System.Text.Json;
using Android.Views;
using Android.Widget;
using Vireo.Downloads;
using Vireo.Media;
using Vireo.Models;

namespace Vireo.Mobile;

public sealed partial class BrowserActivity
{
    // The same collection as desktop's Page Grabber (MainWindow.Grabber.cs): links, pictures (the biggest a srcset offers), media.
    private const string GrabScript = """
        (() => {
            try {
                const seen = new Set(); const results = [];
                const add = (url, name, tag) => {
                    if (!url || typeof url !== 'string') return;
                    try {
                        const u = new URL(url, document.baseURI).href;
                        if (!u.startsWith('http://') && !u.startsWith('https://')) return;
                        if (seen.has(u)) return; seen.add(u);
                        results.push({ url: u, title: (name || '').trim().replace(/[\r\n\t]+/g, ' ').slice(0, 100), tag: tag });
                    } catch {}
                };
                for (const a of document.querySelectorAll('a[href]')) add(a.getAttribute('href'), a.textContent || a.title || a.getAttribute('download'), 'a');
                for (const img of document.querySelectorAll('img[src], img[data-src], img[srcset]')) {
                    add(img.currentSrc || img.src || img.getAttribute('data-src'), img.alt || img.title, 'img');
                    const sets = (img.getAttribute('srcset') || '').split(',').map(x => x.trim().split(/\s+/));
                    const best = sets.filter(x => x[0]).sort((a, b) => parseFloat(b[1] || '0') - parseFloat(a[1] || '0'))[0];
                    if (best) add(best[0], img.alt || img.title, 'img');
                }
                for (const m of document.querySelectorAll('video, audio, source')) { add(m.src || m.getAttribute('src'), m.title, m.tagName.toLowerCase()); if (m.poster) add(m.poster, m.title, 'img'); }
                return JSON.stringify(results);
            } catch { return '[]'; }
        })()
        """;

    private static readonly HashSet<string> PageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { "html", "htm", "xhtml", "php", "asp", "aspx", "jsp", "cgi", "js", "mjs", "css", "json", "xml", "map", "woff", "woff2", "ttf", "otf" };

    /// <summary>Every picture, document, archive and sound on the page, sorted by kind; the ticked ones are downloaded.</summary>
    public void ShowGrabber()
    {
        if (_active is not { View: { } view } tab) return;
        view.EvaluateJavascript(GrabScript, new JsResult(json => RunOnUiThread(() => ShowGrabbed(tab, Collect(tab, json)))));
    }

    private static List<GrabbedItem> Collect(Tab tab, string json)
    {
        var list = new List<GrabbedItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Streams Vireo found on the page come first.
        foreach (var m in tab.Media.Snapshot().Where(m => m.Status == MediaStatus.Ready))
        {
            var best = m.Choices.FirstOrDefault(c => !c.AudioOnly) ?? m.Choices.FirstOrDefault();
            if (best is null || !seen.Add(best.Url)) continue;
            var title = string.IsNullOrWhiteSpace(m.Title) ? tab.Title : m.Title;
            var ext = m.Kind == MediaKind.File ? m.Container : "mp4";
            list.Add(new GrabbedItem { Url = best.Url, FileName = $"{FileNaming.Sanitize(title)}.{ext}", Title = title, Extension = ext, Category = GrabCategory.Media, StreamMedia = m, IsSelected = true });
        }
        try
        {
            // The engine gives the page's string back as a JSON string: read it twice.
            using var outer = JsonDocument.Parse(json);
            var inner = outer.RootElement.ValueKind == JsonValueKind.String ? outer.RootElement.GetString() ?? "[]" : json;
            using var doc = JsonDocument.Parse(inner);
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var url = el.GetProperty("url").GetString();
                if (string.IsNullOrWhiteSpace(url) || !seen.Add(url)) continue;
                var title = el.GetProperty("title").GetString();
                var tag = el.GetProperty("tag").GetString();
                string ext = "", name = "";
                try
                {
                    var path = new Uri(url).AbsolutePath;
                    var raw = path[(path.LastIndexOf('/') + 1)..];
                    var dot = raw.LastIndexOf('.');
                    if (dot >= 0) { ext = raw[(dot + 1)..].ToLowerInvariant(); name = Uri.UnescapeDataString(raw); }
                }
                catch { }
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = !string.IsNullOrWhiteSpace(title) ? FileNaming.Sanitize(title) : "download";
                    if (ext.Length > 0) name += "." + ext;
                }
                var category = GrabbedItem.ClassifyExtension(ext);
                if (category == GrabCategory.Other) category = tag is "img" ? GrabCategory.Images : tag is "video" or "audio" ? GrabCategory.Media : category;
                if (category == GrabCategory.Other && (ext.Length == 0 || PageExtensions.Contains(ext))) continue;
                list.Add(new GrabbedItem { Url = url, FileName = name, Title = title, Extension = ext, Category = category, IsSelected = category is GrabCategory.Media or GrabCategory.Documents or GrabCategory.Archives });
            }
        }
        catch { }
        return list;
    }

    private void ShowGrabbed(Tab tab, List<GrabbedItem> items)
    {
        var sheet = new Sheet(this);
        var title = Ui.Label(this, "Page Grabber", 16, Ui.Text, Ui.Bold(this));
        title.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 2), 0, Ui.Dp(this, 4));
        sheet.Add(title);
        var sub = Ui.Label(this, items.Count == 0 ? "No pictures, documents, archives or sounds on this page." : $"{items.Count} files on this page. Tick the ones to download.", 12.5f, Ui.Muted);
        sub.SetPadding(Ui.Dp(this, 4), 0, 0, Ui.Dp(this, 8));
        sheet.Add(sub);
        var go = Ui.Label(this, "", 14, Ui.AccentInk, Ui.Bold(this));
        void Count() => go.Text = $"Download {items.Count(i => i.IsSelected)}";
        foreach (var group in items.GroupBy(i => i.Category).OrderBy(g => g.Key))
        {
            var head = Ui.Label(this, group.Key switch { GrabCategory.Media => "Video and sound", GrabCategory.Images => "Pictures", GrabCategory.Documents => "Documents", GrabCategory.Archives => "Archives", _ => "Other files" } + $" ({group.Count()})", 12, Ui.Muted, Ui.SemiBold(this));
            head.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 10), 0, Ui.Dp(this, 2));
            sheet.Add(head);
            foreach (var item in group.Take(80))
            {
                var box = new CheckBox(this) { Checked = item.IsSelected, Text = item.FileName };
                box.SetTextColor(Ui.Text);
                box.SetTextSize(Android.Util.ComplexUnitType.Sp, 13.5f);
                box.ButtonTintList = Android.Content.Res.ColorStateList.ValueOf(Ui.Accent);
                box.SetSingleLine(true);
                box.Ellipsize = Android.Text.TextUtils.TruncateAt.Middle;
                box.CheckedChange += (_, e) => { item.IsSelected = e.IsChecked; Count(); };
                sheet.Add(box);
            }
        }
        if (items.Count > 0)
        {
            Count();
            go.Gravity = GravityFlags.Center;
            go.SetPadding(0, Ui.Dp(this, 13), 0, Ui.Dp(this, 13));
            go.SetBackgroundDrawable(Ui.Round(this, Ui.Accent, 14));
            go.Click += (_, _) => { sheet.Dismiss(); DownloadGrabbed(tab, items.Where(i => i.IsSelected).ToList()); };
            var lp = new LinearLayout(this);
            lp.SetPadding(0, Ui.Dp(this, 12), 0, 0);
            lp.AddView(go, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
            sheet.Add(lp);
        }
        sheet.Show();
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
        public void OnReceiveValue(Java.Lang.Object? value) => done(value?.ToString() ?? "[]");
    }
}
