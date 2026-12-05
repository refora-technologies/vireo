using System.Text.Json;
using Android.Webkit;
using AndroidX.WebKit;
using Vireo.Downloads;
using Vireo.Services;
using AWebView = Android.Webkit.WebView;

namespace Vireo.Mobile;

/// <summary>
/// Messages from pages (the same ones desktop Vireo's pages and scripts send). Any page may ask for its hiding rules and
/// report a blocked pop-up; only Vireo's own pages (https://vireo.test, top frame) may change settings, start downloads
/// or read the download list.
/// </summary>
public sealed class PageMessages(BrowserActivity owner, Tab tab) : Java.Lang.Object, WebViewCompat.IWebMessageListener
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void OnPostMessage(AWebView view, WebMessageCompat message, Android.Net.Uri sourceOrigin, bool isMainFrame, JavaScriptReplyProxy replyProxy)
    {
        try
        {
            using var doc = JsonDocument.Parse(message.Data ?? "{}");
            var root = doc.RootElement;
            var type = root.TryGetProperty("t", out var t) ? t.GetString() ?? "" : "";
            void Reply(object o) { try { replyProxy.PostMessage(JsonSerializer.Serialize(o, Json)); } catch { /* the page went away */ } }

            switch (type)
            {
                case "hello" or "names":
                    if (!VireoApp.Instance.Settings.BlockAds || Sites.AdsAllowed(tab.Url)) return;
                    // Worked out away from the screen's thread (a big page sends hundreds of names while it scrolls);
                    // only the answer is handed back on it.
                    var host = Sites.HostOf(tab.Url);
                    var hello = type == "hello";
                    var classes = hello ? [] : Strings(root, "c").ToList();
                    var ids = hello ? [] : Strings(root, "i").ToList();
                    _ = Task.Run(() =>
                    {
                        var css = hello ? Filters.Engine.CosmeticCss(host) : Filters.Engine.CssForNames(classes, ids, host);
                        if (css.Length > 0) owner.RunOnUiThread(() => Reply(new { t = "css", css }));
                    });
                    return;
                case "guard-hello":
                    Reply(new { t = "guard-config", on = VireoApp.Instance.Settings.BlockPopups });
                    return;
                case "popup-blocked":
                    if (VireoApp.Instance.Settings.BlockPopups) { tab.CountPopup(); owner.ShieldChanged(tab); }
                    return;
                case "dl-name":
                    var named = root.TryGetProperty("url", out var nu) ? nu.GetString() ?? "" : "";
                    var given = root.TryGetProperty("name", out var nn) ? Path.GetFileName(nn.GetString() ?? "") : "";
                    if (named.Length > 0 && given.Length > 0) lock (tab.DownloadNames) tab.DownloadNames[named] = (given, DateTime.Now);
                    return;
                case "blob-dl":
                    BlobFiles.OnMessage(owner, tab, root);
                    return;
                case "mem":
                    if (isMainFrame) owner.OnPageMemory(tab, root);
                    return;
                case "readerable":
                    if (isMainFrame) tab.Readable = root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
                    return;
                case "playing":
                    tab.Playing = root.TryGetProperty("on", out var on) && on.GetBoolean();
                    owner.PlayingChanged(tab);
                    return;
                case "yt-ad":
                    tab.CountBlocked("youtube-ad:" + Guid.NewGuid().ToString("N"), 0);
                    owner.ShieldChanged(tab);
                    return;
            }

            if (tab.Media.OnMessage(type, root, isMainFrame, replyProxy)) { owner.MediaChanged(tab); return; }

            // Everything below is for Vireo's own pages only.
            if (sourceOrigin.Host != PageAssets.Host || sourceOrigin.Scheme != "https" || !isMainFrame) return;
            var app = VireoApp.Instance;
            switch (type)
            {
                case "home-hello":
                    Reply(owner.HomeData());
                    return;
                case "reader-hello":
                    if (BrowserActivity.IsReaderUrl(tab.Url) && owner.ReaderArticleFor(tab) is { } article) Reply(article);
                    return;
                case "reader-close":
                    owner.CloseReader(tab);
                    return;
                case "search":
                    owner.Navigate(root.GetProperty("q").GetString() ?? "");
                    return;
                case "open-panel":
                    owner.Open(PageAssets.DownloadsPage);
                    return;
                case "home-private":
                    owner.NewTab(null, isPrivate: true);
                    return;
                case "home-search":
                    owner.HomeSearch();
                    return;
                case "home-tab":
                    owner.HomeShowTab(root.GetProperty("id").GetInt32());
                    return;
                case "home-tabs":
                    owner.HomeAllTabs();
                    return;
                case "home-free":
                    owner.FreeMemory();
                    Reply(owner.HomeData());
                    return;
                case "home-dl":
                    owner.DownloadAction(root.GetProperty("id").GetString() ?? "", "open");
                    return;
                case "site-add" or "site-edit":
                    owner.EditSite(root);
                    Reply(owner.HomeData());
                    return;
                case "site-remove":
                    var gone = root.TryGetProperty("url", out var g) ? g.GetString() ?? "" : "";
                    app.Settings.PinnedSites.RemoveAll(p => p.Url == gone);
                    app.Settings.Commit();
                    Reply(owner.HomeData());
                    return;
                case "quick-dl":
                    var link = root.GetProperty("url").GetString() ?? "";
                    _ = owner.QuickDownloadAsync(link).ContinueWith(r =>
                    {
                        var (ok, text) = r.IsCompletedSuccessfully ? r.Result : (false, "That link could not be read.");
                        owner.RunOnUiThread(() => Reply(new { t = "quick-dl-result", ok, text }));
                    });
                    return;
                case "drawn":
                    owner.RunOnUiThread(() => owner.HubPageDrawn(tab));
                    return;
                case "dls-hello":
                    Reply(owner.DownloadsData());
                    return;
                case "dls-act":
                    owner.DownloadAction(root.GetProperty("id").GetString() ?? "", root.GetProperty("a").GetString() ?? "");
                    Reply(owner.DownloadsData());
                    return;
                case "set-hello":
                    Reply(SettingsPage.Data());
                    return;
                case "set":
                    SettingsPage.Apply(owner, root.GetProperty("k").GetString() ?? "", root.GetProperty("v"));
                    Reply(SettingsPage.Data());
                    return;
                case "set-act":
                    SettingsPage.Act(owner, root.GetProperty("a").GetString() ?? "");
                    Reply(SettingsPage.Data());
                    return;
                case "grab-hello":
                    Reply(owner.GrabData());
                    return;
                case "grab-go":
                    owner.GrabDownload(root.GetProperty("picked").EnumerateArray().Select(x => x.GetInt32()).ToList());
                    return;
                case "grab-close":
                    owner.GrabClosed();
                    return;
                case "lib-hello":
                    Reply(LibraryData());
                    return;
                case "lib-open":
                    owner.Navigate(root.GetProperty("url").GetString() ?? "");
                    return;
                case "lib-remove":
                    var which = root.GetProperty("which").GetString();
                    var url = root.GetProperty("url").GetString() ?? "";
                    if (which == "bookmarks") app.Library.RemoveBookmark(url); else app.Library.RemoveHistory(url);
                    Reply(LibraryData());
                    return;
                // Bookmark folders (the same store as desktop's): new, rename, delete (with Undo), and moving a bookmark.
                case "lib-folder-new":
                    var parent = root.TryGetProperty("parent", out var pa) ? pa.GetString() ?? "" : "";
                    owner.RunOnUiThread(() => owner.Dialogs.Prompt("New folder", "", "", name =>
                    {
                        if (string.IsNullOrWhiteSpace(name)) return;
                        app.Library.AddFolder(name.Trim(), parent);
                        Reply(LibraryData());
                    }));
                    return;
                case "lib-folder-rename":
                    var rid = root.GetProperty("id").GetString() ?? "";
                    var old = root.TryGetProperty("title", out var ot) ? ot.GetString() ?? "" : "";
                    owner.RunOnUiThread(() => owner.Dialogs.Prompt("Rename folder", "", old, name =>
                    {
                        if (string.IsNullOrWhiteSpace(name)) return;
                        app.Library.RenameFolder(rid, name.Trim());
                        Reply(LibraryData());
                    }));
                    return;
                case "lib-folder-remove":
                    var did = root.GetProperty("id").GetString() ?? "";
                    var dname = root.TryGetProperty("title", out var dt) ? dt.GetString() ?? "" : "";
                    owner.RunOnUiThread(() => owner.Dialogs.Confirm($"Delete \"{dname}\"?", "The bookmarks and folders in it go too.", "Delete", ok =>
                    {
                        if (!ok || app.Library.RemoveFolder(did) is not { } removed) return;
                        Reply(LibraryData());
                        owner.Say("Folder deleted", "Undo", () => { app.Library.Restore(removed); Reply(LibraryData()); });
                    }));
                    return;
                case "lib-move":
                    app.Library.MoveBookmark(root.GetProperty("url").GetString() ?? "", root.TryGetProperty("folder", out var mf) ? mf.GetString() ?? "" : "");
                    Reply(LibraryData());
                    return;
                case "lib-clear":
                    // How far back: the last hour, today, 7 days, 4 weeks, or everything (asked once more first).
                    var range = root.TryGetProperty("range", out var rg) ? rg.GetString() ?? "all" : "all";
                    var (since, what) = range switch
                    {
                        "hour" => (DateTime.Now.AddHours(-1), "the last hour"),
                        "today" => (DateTime.Today, "today"),
                        "week" => (DateTime.Now.AddDays(-7), "the last 7 days"),
                        "month" => (DateTime.Now.AddDays(-28), "the last 4 weeks"),
                        _ => (DateTime.MinValue, ""),
                    };
                    owner.RunOnUiThread(() => owner.Dialogs.Confirm(what.Length == 0 ? "Clear all history?" : $"Clear history from {what}?",
                        what.Length == 0 ? "Every page you visited goes from History. Bookmarks stay." : "Pages you visited in that time go from History. Bookmarks stay.", "Clear", ok =>
                    {
                        if (!ok) return;
                        if (what.Length == 0) { app.Library.ClearHistory(); BrowserActivity.ForgetLearned(); SiteIcons.Clear(); }
                        else app.Library.RemoveHistorySince(since);
                        Reply(LibraryData());
                    }));
                    return;
            }
        }
        catch (Exception e) { Crash.Log("a message from a page", e); }
    }

    private static IEnumerable<string> Strings(JsonElement root, string name) =>
        root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Take(1500).ToList() : [];

    private static object LibraryData()
    {
        var lib = VireoApp.Instance.Library;
        return new
        {
            t = "lib",
            bookmarks = lib.Bookmarks.Take(2000).Select(b => new { url = b.Url, title = b.Title.Length > 0 ? b.Title : b.Url, when = Format.When(b.AddedAt), folder = b.Folder }),
            folders = lib.Folders.OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase).Select(f => new { id = f.Id, title = f.Title, parent = f.Parent }),
            history = lib.History.Take(3000).Select(h => new { url = h.Url, title = h.Title.Length > 0 ? h.Title : h.Url, at = new DateTimeOffset(h.LastVisit).ToUnixTimeMilliseconds(), visits = h.Visits }),
        };
    }
}
