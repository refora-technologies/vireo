using System.Text.Json;
using Android.Content;
using Android.Content.PM;
using Android.Webkit;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo.Mobile;

public sealed partial class BrowserActivity
{
    /// <summary>A link a page gives to download: Vireo's own engine takes it, with the page's cookies (signed-in downloads work).</summary>
    public void StartDownload(Tab tab, string url, string? userAgent, string? disposition, string? mime)
    {
        AskNotificationsOnce();
        // The name the page gave the link wins over the server's; then the server's, then one from the address.
        var name = tab.NameFor(url) ?? URLUtil.GuessFileName(url, disposition, mime) ?? "download";
        if (url.StartsWith("data:")) { SaveDataUrl(url, name); LeaveBlankTab(tab, url); return; }
        if (url.StartsWith("blob:")) { BlobFiles.Fetch(this, tab, url, name, mime); return; }
        var cookie = CookieManager.Instance?.GetCookie(url);
        var engine = tab.Private ? App.PrivateEngine : App.Downloads;
        var item = engine.Add(new DownloadRequest(url, name, tab.Top.StartsWith("http") && tab.Top != url ? tab.Top : tab.Url.StartsWith("http") && tab.Url != url ? tab.Url : null, userAgent, cookie), out var continued);
        BackgroundDownloads.Kick(this);
        Say(continued ? $"Carrying on with {item.FileName}" : $"Downloading {(item.FileName.Length > 0 ? item.FileName : name)}", "View", () => Open(PageAssets.DownloadsPage));
        LeaveBlankTab(tab, url);
    }

    /// <summary>A tab that was opened only to fetch a file (a link from another app, or a "download" link that opened a tab) shows nothing: it closes, as in other browsers.</summary>
    private void LeaveBlankTab(Tab tab, string url)
    {
        if (tab.View is not { } v || v.CanGoBack() || _tabs.Count < 2) return;
        if (tab.Url == url || tab.Url.Length == 0 || tab.Url == "about:blank" || (tab.Title.Length == 0 && tab.Opener is not null))
            CloseTab(tab, quiet: true);
    }

    /// <summary>A file written into the link itself (data:...): saved as it is.</summary>
    private void SaveDataUrl(string url, string name)
    {
        try
        {
            var comma = url.IndexOf(',');
            var meta = url[5..comma];
            var payload = url[(comma + 1)..];
            var bytes = meta.Contains(";base64") ? Convert.FromBase64String(payload) : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            var path = BlobFiles.FreePath(App.Settings.DownloadFolder, name);
            File.WriteAllBytes(path, bytes);
            Media.Scan(this, path);
            Say($"Saved {Path.GetFileName(path)}", "Open", () => { try { StartActivity(Files.OpenIntent(this, path, null)); } catch { Say("No app here opens this kind of file"); } });
        }
        catch (Exception e) { Crash.Log("saving a data: link", e); Say("That file could not be saved"); }
    }

    /// <summary>A pasted or shared link: a stream playlist, or a file.</summary>
    public async Task<(bool Ok, string Text)> QuickDownloadAsync(string link)
    {
        link = link.Trim();
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return (false, "That is not a web address.");
        AskNotificationsOnce();
        var path = u.AbsolutePath.ToLowerInvariant();
        var engine = App.Downloads;
        // A video page or a stream (a YouTube link shared from its app, an .m3u8 or .mpd): read for its qualities and the
        // best one saved, joined into one file when picture and sound come apart (desktop's way). Never the page itself.
        var videoId = Vireo.Media.YouTube.VideoId(link);
        var stream = path.EndsWith(".m3u8") || path.EndsWith(".mpd") || link.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || link.Contains(".mpd", StringComparison.OrdinalIgnoreCase);
        if (videoId is not null || stream)
        {
            var hub = _linkHub ??= new MediaHub(this, new Tab { Media = null! });
            var media = await hub.ReadAsync(new Vireo.Media.DetectedMedia
            {
                Url = videoId is not null ? $"https://www.youtube.com/watch?v={videoId}" : link,
                Kind = videoId is not null ? Vireo.Media.MediaKind.YouTube : link.Contains(".mpd", StringComparison.OrdinalIgnoreCase) ? Vireo.Media.MediaKind.Dash : Vireo.Media.MediaKind.Hls,
                VideoKey = videoId, Container = "mp4", Title = "",
            });
            switch (media.Status)
            {
                case Vireo.Media.MediaStatus.Protected: return (false, "This video is protected (DRM). Vireo does not download protected video.");
                case Vireo.Media.MediaStatus.Failed: return (false, MediaHub.Explain(media));
                case Vireo.Media.MediaStatus.Probing: return (false, "The link took too long to answer.");
            }
            if (media.Download is { } already) return (true, $"Already downloading {already.FileName}");
            var best = media.Choices.FirstOrDefault(c => !c.AudioOnly) ?? media.Choices.FirstOrDefault();
            if (best is null) return (false, "Nothing to download was found at that link.");
            RunOnUiThread(() => hub.Start(media, best));
            return (true, $"Downloading {best.Label}: {(media.Title.Length > 0 ? media.Title : u.Host)}");
        }
        var item = engine.Add(new DownloadRequest(link));
        RunOnUiThread(() => BackgroundDownloads.Kick(this));
        await Task.Yield();
        return (true, $"Downloading {(item.FileName.Length > 0 ? item.FileName : link)}");
    }

    private MediaHub? _linkHub; // reads links handed to Vireo on their own (not a page's finds)
    private bool _askedNotifications;
    private void AskNotificationsOnce()
    {
        if (_askedNotifications) return;
        _askedNotifications = true;
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Permission.Granted)
            RunOnUiThread(() => RequestPermissions([Android.Manifest.Permission.PostNotifications], 43));
        if (!OperatingSystem.IsAndroidVersionAtLeast(29) && CheckSelfPermission(Android.Manifest.Permission.WriteExternalStorage) != Permission.Granted)
            RunOnUiThread(() => RequestPermissions([Android.Manifest.Permission.WriteExternalStorage], 44));
    }

    // ---- What Vireo's pages show ----

    private static (string Number, string Unit) SpeedParts(double speed)
    {
        var text = Format.Speed(speed);
        return text.Length == 0 || !text.Contains(' ') ? ("0", "KB/s") : (text[..text.IndexOf(' ')], text[(text.IndexOf(' ') + 1)..]);
    }

    private static string Detail(DownloadItem i) => i.State switch
    {
        DownloadState.Completed => $"{Format.Bytes(i.Total > 0 ? i.Total : i.Downloaded)} · {Format.When(i.CompletedAt ?? i.CreatedAt)}",
        DownloadState.Failed => i.Error == "The file is no longer where it was saved." ? "File moved or deleted" : i.Error ?? "Failed",
        DownloadState.Paused => (VireoApp.Instance.Activity?.WaitingForWifi(i) == true ? "Waiting for Wi-Fi · "
            : VireoApp.Instance.EngineOf(i).WaitingForNetwork(i) ? "Waiting for the internet · " : "Paused · ") + Format.Bytes(i.Downloaded) + (i.Total > 0 ? $" of {Format.Bytes(i.Total)}" : ""),
        // Reconnecting after a change of network, or waiting for the internet to come back: said, not a speed of nothing.
        DownloadState.Downloading when i.Speed < 1 && i.Note is { } note && note.StartsWith("Reconnecting", StringComparison.Ordinal) =>
            note.Replace("Reconnecting: waiting", "Waiting") + " · " + Format.Bytes(i.Downloaded) + (i.Total > 0 ? $" of {Format.Bytes(i.Total)}" : ""),
        DownloadState.Queued => "Waiting for a free slot",
        DownloadState.Cancelled => "Cancelled",
        _ => string.Join(" · ", new[]
        {
            Format.Bytes(i.Downloaded) + (i.Total > 0 ? " of " + Format.Bytes(i.Total) : ""), Format.Speed(i.Speed),
            i.Speed > 1 && i.Total > 0 ? Format.Eta(TimeSpan.FromSeconds((i.Total - i.Downloaded) / i.Speed)) : "",
            i.ActiveConnections > 1 ? $"{i.ActiveConnections} connections" : "",
        }.Where(s => s.Length > 0)),
    };

    private static string StateName(DownloadState s) => s switch
    {
        DownloadState.Completed => "done", DownloadState.Paused => "paused", DownloadState.Failed => "failed",
        DownloadState.Cancelled => "cancelled", DownloadState.Queued => "queued", _ => "",
    };

    private static double Pct(DownloadItem i) => i.State == DownloadState.Completed ? 1.0 : i.Total > 0 ? Math.Clamp((double)i.Downloaded / i.Total, 0, 1) : 0;

    /// <summary>
    /// The start page's numbers (Signal): blocked this week with a bar for each day, today's count, sleeping tabs and the
    /// shortcuts, each with the icon kept from a visit. Downloads are not on the start page (they are in the dock).
    /// </summary>
    public object HomeData()
    {
        var priv = _active?.Private ?? false;
        var week = BlockStats.Week();
        var (ads, trackers) = BlockStats.Today();
        var kinds = BlockStats.WeekKinds();
        var hidden = _tabs.Where(t => t != _active && !t.Private).ToList();
        return new
        {
            t = "home", priv,
            week, weekTotal = week.Sum(), weekAds = kinds.Ads, weekTrackers = kinds.Trackers, lastWeek = kinds.LastWeek, today = ads + trackers,
            tabs = _tabs.Count(t => !t.Private), asleep = hidden.Count(t => t.View is null), awake = hidden.Count(t => t.View is not null && !t.Playing && !t.Pinned),
            recent = priv ? [] : RecentTabs(),
            top = SitesInOrder().Select(p => new { title = p.Title, url = p.Url, icon = Uri.TryCreate(p.Url, UriKind.Absolute, out var u) ? SiteIcons.Key(u.Host) + ".png" : "" }),
            cont = priv ? [] : ContinueItems(),
            suggest = priv ? [] : HabitSuggestions(),
            engine = SearchEngines.For(App.Settings.SearchTemplate, App.Settings)?.Name ?? "Search",
        };
    }

    // ---- The start page's "Jump back in": the other tabs, last shown first, with the top of each page's picture ----

    private readonly Dictionary<int, (Android.Graphics.Bitmap Src, byte[]? Jpg)> _thumbs = [];

    private object[] RecentTabs()
    {
        var list = _tabs.Where(t => !t.Private && t != _active && !t.IsStartPage && !t.IsInternal && t.Url.Length > 0)
            .OrderByDescending(t => t.LastShown).Take(6).ToList();
        lock (_thumbs)
            foreach (var gone in _thumbs.Keys.Where(id => _tabs.All(t => t.Id != id)).ToList()) _thumbs.Remove(gone);
        return [.. list.Select(t => (object)new
        {
            id = t.Id, title = t.Title.Length > 0 ? t.Title : t.Host, host = SiteIcons.Key(t.Host),
            icon = t.Host.Length > 0 ? SiteIcons.Key(t.Host) + ".png" : "", pic = ThumbFor(t),
        })];
    }

    /// <summary>
    /// Where the start page gets a tab's picture (the card is 152 x 112). Only the address is made here, on the main
    /// thread; the small JPEG is made the first time the page asks for it, on the page server's thread (see Thumb).
    /// </summary>
    private string ThumbFor(Tab t)
    {
        if (t.Picture is not { IsRecycled: false } bmp) return "";
        lock (_thumbs)
            if (!_thumbs.TryGetValue(t.Id, out var c) || c.Src != bmp) _thumbs[t.Id] = (bmp, null);
        return $"thumb/{t.Id}-{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(bmp)}.jpg";
    }

    /// <summary>For the page server (its own thread): a tab's picture as a small JPEG, made once per picture.</summary>
    public byte[]? Thumb(int id)
    {
        Android.Graphics.Bitmap src;
        lock (_thumbs)
        {
            if (!_thumbs.TryGetValue(id, out var c)) return null;
            if (c.Jpg is { } done) return done;
            src = c.Src;
        }
        try
        {
            if (src.IsRecycled) return null;
            var h = Math.Min(src.Height, src.Width * 112 / 152);
            using var top = Android.Graphics.Bitmap.CreateBitmap(src, 0, 0, src.Width, h)!;
            using var ms = new MemoryStream();
            top.Compress(Android.Graphics.Bitmap.CompressFormat.Jpeg!, 80, ms);
            var jpg = ms.ToArray();
            lock (_thumbs) if (_thumbs.TryGetValue(id, out var now) && now.Src == src) _thumbs[id] = (src, jpg);
            return jpg;
        }
        catch { return null; } // the picture went away meanwhile
    }

    /// <summary>The start page's search box: typing happens in the bar, near the thumb.</summary>
    public void HomeSearch() => StartEditing();

    public void HomeShowTab(int id)
    {
        if (_tabs.FirstOrDefault(t => t.Id == id) is { } tab) Show(tab);
    }

    public void HomeAllTabs() => ShowTabGrid();

    /// <summary>The Downloads page: every download, newest first.</summary>
    public object DownloadsData()
    {
        var all = App.Downloads.Items.Concat(App.PrivateDownloads?.Items ?? []).Where(i => i.Parent is null && i.State != DownloadState.Cancelled).ToList();
        var (number, unit) = SpeedParts(_speeds.Count > 0 ? _speeds[^1] : 0);
        return new
        {
            t = "dls", speedNumber = number, speedUnit = unit, speeds = _speeds,
            active = all.Count(i => i.State == DownloadState.Downloading),
            items = all.OrderByDescending(i => i.State is DownloadState.Downloading or DownloadState.Queued).ThenByDescending(i => i.CompletedAt ?? i.CreatedAt).Take(300).Select(i => new
            {
                id = i.Id, name = i.FileName.Length > 0 ? i.FileName : i.Url, ext = Ext(i.FileName), kind = FileTypes.KindOf(i.FileName),
                pct = Pct(i), state = StateName(i.State), detail = Detail(i), priv = App.PrivateDownloads?.Items.Contains(i) == true,
            }),
        };
    }

    private static string Ext(string name)
    {
        var e = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        return e.Length is > 0 and <= 4 ? e : "FILE";
    }

    public void DownloadAction(string id, string action)
    {
        var item = App.AllDownloads().FirstOrDefault(i => i.Id == id);
        if (item is null) return;
        var engine = App.EngineOf(item);
        var path = Path.Combine(item.Folder, item.FileName);
        switch (action)
        {
            case "pause": engine.Pause(item); break;
            case "resume" or "retry": engine.Resume(item); BackgroundDownloads.Kick(this); break;
            case "cancel": engine.Cancel(item); break;
            case "remove": engine.Remove(item); break;
            case "delete": engine.Remove(item, deleteFile: true); break;
            case "open":
                if (File.Exists(path)) { try { StartActivity(Files.OpenIntent(this, path, item.ContentType)); } catch { Say("No app here opens this kind of file"); } }
                else Say("The file is no longer there");
                break;
            case "share":
                if (!File.Exists(path)) { Say("The file is no longer there"); break; }
                var share = new Intent(Intent.ActionSend).SetType(Files.MimeFor(path, item.ContentType)).PutExtra(Intent.ExtraStream, Files.UriFor(this, path)).AddFlags(ActivityFlags.GrantReadUriPermission);
                StartActivity(Intent.CreateChooser(share, "Share"));
                break;
            case "link": Copy(item.Url); break;
            case "checksum": CheckChecksum(item); break;
        }
    }

    /// <summary>"Add site" on the start page: only web addresses, at most ten.</summary>
    public void EditSite(JsonElement root)
    {
        var s = App.Settings;
        var title = (root.TryGetProperty("title", out var tt) ? tt.GetString() ?? "" : "").Trim();
        var raw = (root.TryGetProperty("url", out var uu) ? uu.GetString() ?? "" : "").Trim();
        if (!Uri.TryCreate(raw.Contains("://") ? raw : "https://" + raw, UriKind.Absolute, out var site) || site.Scheme is not ("http" or "https") || !site.Host.Contains('.')) return;
        if (title.Length == 0) title = site.Host.StartsWith("www.") ? site.Host[4..] : site.Host;
        if (title.Length > 40) title = title[..40];
        var old = root.TryGetProperty("old", out var oo) ? oo.GetString() : null;
        var entry = new PinnedSite(title, site.ToString());
        var at = old is null ? -1 : s.PinnedSites.FindIndex(p => p.Url == old);
        s.PinnedSites.RemoveAll(p => p.Url == entry.Url && p.Url != old);
        if (at >= 0) s.PinnedSites[at] = entry;
        else if (s.PinnedSites.Count < 10) s.PinnedSites.Add(entry);
        s.Commit();
    }
}

/// <summary>A page's download links go to Vireo's engine.</summary>
public sealed class DownloadHandler(BrowserActivity owner, Tab tab) : Java.Lang.Object, IDownloadListener
{
    public void OnDownloadStart(string? url, string? userAgent, string? contentDisposition, string? mimetype, long contentLength)
    {
        if (url is null) return;
        // A PDF to read opens in Vireo's reader, in this tab (Download is there); an explicit attachment still downloads.
        if (PdfViewer.IsReadable(url, mimetype, contentDisposition)) { owner.RunOnUiThread(() => tab.View?.LoadUrl(PdfViewer.For(url))); return; }
        // A moment's wait: the page's note of the name it gave the link (netwatch.js) comes in just after this call.
        owner.RunOnUiThread(() => owner.Root.PostDelayed(() => owner.StartDownload(tab, url, userAgent, contentDisposition, mimetype), 350));
    }
}
