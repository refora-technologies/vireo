using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Downloads;
using Vireo.Media;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The start page: live download speed, what is downloading, your sites, what was blocked, and a box to download any link.
public partial class MainWindow
{
    private DispatcherTimer? _homeTimer;
    private readonly List<double> _speeds = [];
    private const int SpeedSamples = 60;
    private string _homeTopKey = "";
    private string _homeContinueKey = "";
    private string _homeSuggestKey = "";
    private static readonly Dictionary<string, string> s_appIconUris = [];

    /// <summary>The start page's address; the look rides along after the #, so the page is drawn in it from the first frame.</summary>
    internal string StartPageUrl => $"https://{StartHost}/newtab.html" + (_private ? "#private" : App.LightLook ? "#light" : App.BlackLook ? "#black" : "");

    /// <summary>A picture of a page once it has loaded (320 px wide, a JPEG), for "Jump back in". Never in a private window.</summary>
    internal async Task KeepPictureAsync(BrowserTab tab, CoreWebView2 core, bool settle = true)
    {
        if (_private || tab.IsStartPage) return;
        if (settle) await Task.Delay(900); // let it settle (fonts, the first pictures)
        if (tab != Active || tab.View is not { IsVisible: true } || tab.IsStartPage) return;
        try
        {
            using var shot = new System.IO.MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, shot);
            var bytes = shot.ToArray();
            // Shrinking and saving it again happen off the window's thread (the picture is full size until then).
            tab.Picture = await Task.Run(() =>
            {
                var image = new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit();
                image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 480;
                image.StreamSource = new System.IO.MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 72 };
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                using var small = new System.IO.MemoryStream();
                encoder.Save(small);
                return "data:image/jpeg;base64," + Convert.ToBase64String(small.ToArray());
            });
        }
        catch { /* the page went away, or the engine could not draw it */ }
    }

    private void StartHome()
    {
        _homeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var ticks = 0;
        _homeTimer.Tick += (_, _) => { SampleSpeed(); SendHome(); if (++ticks % 30 == 0) _ = Task.Run(BlockDays.Save); }; // the counts are written off the window's thread
        Closed += (_, _) => BlockDays.Save();
        _homeTimer.Start();
        Closed += (_, _) => _homeTimer?.Stop();
    }

    private void SampleSpeed()
    {
        var speed = Downloads.Items.Where(i => i.State == DownloadState.Downloading).Sum(i => i.Speed);
        _speeds.Add(speed);
        if (_speeds.Count > SpeedSamples) _speeds.RemoveAt(0);
    }

    /// <summary>
    /// A message really from the start page: sent by Vireo's own start page document (<paramref name="source"/> is the
    /// sender's address, which a page cannot fake), in a tab Vireo opened. A website that opens the start page's address in a
    /// window of its own gets a page that is told nothing and can ask nothing.
    /// </summary>
    private bool IsOwnStartPage(BrowserTab tab, string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var from) && from.Scheme == "https" && from.Host == StartHost
        && from.AbsolutePath == "/newtab.html" && !tab.OpenedByPage;

    /// <summary>The start page's own messages (the caller has checked they come from it: <see cref="IsOwnStartPage"/>).</summary>
    internal bool HandleHomeMessage(BrowserTab tab, CoreWebView2 core, JsonElement root, string type)
    {
        if (HandleStartMessage(core, root, type)) return true;
        switch (type)
        {
            case "suggest-snooze" or "suggest-never" or "suggest-forget":
                // "Suggested for now": not today, never this site, or forget what was learned of it.
                var host = root.TryGetProperty("host", out var hh) ? hh.GetString() ?? "" : "";
                if (_private || host.Length == 0 || host.Length > 253) return true;
                var habits = HabitsNow;
                var before = habits.Copy(host);
                var name = before?.Title is { Length: > 0 } t ? t : Habits.HostOf("https://" + host + "/") is { Length: > 0 } h ? h : host;
                if (type == "suggest-snooze") habits.Snooze(host, DateTime.Now);
                else if (type == "suggest-never") habits.NeverSuggest(host);
                else habits.Forget(host);
                habits.Save();
                ForgetShownSuggestions();
                SendHome(core);
                if (type != "suggest-forget")
                    ShowToast(type == "suggest-snooze" ? $"{name} hidden until tomorrow" : $"{name} won't be suggested",
                        type == "suggest-snooze" ? "It can come back in the morning." : "What Vireo learned about it is forgotten.", null,
                        actions: [("Undo", () => { habits.PutBack(host, before); habits.Save(); SuggestionsChanged(); })]);
                return true;
            case "suggest-settings":
                if (!_private) { _settings.SettingsSection = "History and suggestions"; _settings.Commit(); }
                ShowSettings();
                return true;
            case "whatsnew-seen":
                _settings.WhatsNewSeen = Updater.Label(Updater.Current);
                _settings.Commit();
                return true;
            case "home-hello":
                ForgetShownSuggestions(); // a start page just opened: its own row
                SendHome(core);
                return true;
            case "site-add" or "site-edit":
                // Validated here: only web addresses reach the start page (it builds links from them).
                var title = (root.TryGetProperty("title", out var tt) ? tt.GetString() ?? "" : "").Trim();
                var raw = (root.TryGetProperty("url", out var uu) ? uu.GetString() ?? "" : "").Trim();
                if (!Uri.TryCreate(raw.Contains("://") ? raw : "https://" + raw, UriKind.Absolute, out var site) || site.Scheme is not ("http" or "https") || !site.Host.Contains('.')) return true;
                if (title.Length == 0) title = site.Host.StartsWith("www.") ? site.Host[4..] : site.Host;
                if (title.Length > 40) title = title[..40];
                var old = type == "site-edit" && root.TryGetProperty("old", out var oo) ? oo.GetString() : null;
                var at = old is null ? -1 : _settings.PinnedSites.FindIndex(p => p.Url == old);
                var entry = new PinnedSite(title, site.ToString());
                _settings.HiddenSites.Remove(SiteIcons.Key(entry.Url) ?? "");
                _settings.PinnedSites.RemoveAll(p => p.Url == entry.Url && p.Url != old);
                if (at >= 0) _settings.PinnedSites[at] = entry;
                else if (old is not null && _settings.PinnedSites.Count < 10) _settings.PinnedSites.Add(entry); // editing a most-visited site pins it
                else if (_settings.PinnedSites.Count < 10) _settings.PinnedSites.Add(entry);
                if (old is not null && at < 0) _settings.HiddenSites.Add(SiteIcons.Key(old) ?? old);
                _settings.Commit();
                SendHome(core);
                return true;
            case "site-remove":
                var gone = root.TryGetProperty("url", out var gg) ? gg.GetString() ?? "" : "";
                if (_settings.PinnedSites.RemoveAll(p => p.Url == gone) == 0 && SiteIcons.Key(gone) is { } key && !_settings.HiddenSites.Contains(key))
                    _settings.HiddenSites.Add(key);
                _settings.Commit();
                SendHome(core);
                return true;
            case "open-panel":
                ShowDownloads();
                return true;
            case "home-tab":
                // A tab from "Jump back in": by its place, checked against its address (the list may have moved).
                var i = root.TryGetProperty("i", out var ii) ? ii.GetInt32() : -1;
                var want = root.TryGetProperty("url", out var wu) ? wu.GetString() ?? "" : "";
                if (i >= 0 && i < _tabs.Count && _tabs[i].Url == want) _ = ActivateAsync(_tabs[i]);
                else if (_tabs.FirstOrDefault(t => t.Url == want) is { } found) _ = ActivateAsync(found);
                return true;
            case "home-tabs":
                ShowAllTabs();
                return true;
            case "home-private":
                // The mask at the top right of the start page (not in a private window, which has none).
                if (!_private) OpenPrivateWindow();
                return true;
            case "home-app":
                // "Continue where you left off": an installed app opens in its own window.
                if (root.TryGetProperty("id", out var ai) && ai.GetString() is { } appId && Profile.Apps.Find(appId) is { Installed: true } app) _ = OpenAppAsync(app);
                return true;
            case "home-free":
                _ = Dispatcher.InvokeAsync(async () => { await FreeMemoryNowAsync(); SendHome(core); });
                return true;
            case "quick-dl":
                var link = root.GetProperty("url").GetString() ?? "";
                _ = Dispatcher.InvokeAsync(async () =>
                {
                    var (ok, text) = await QuickDownloadAsync(link);
                    try { core.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = "quick-dl-result", ok, text })); } catch { /* the page went away */ }
                });
                return true;
        }
        return false;
    }

    /// <summary>Only start pages that are on screen get the numbers: hidden ones would only waste the effort.</summary>
    private void SendHome(CoreWebView2? only = null)
    {
        if (_private && only is null) return;
        // Only a start page Vireo opened: one a website opened (window.open of the start page's address) is told nothing.
        var targets = only is not null ? [only] : _tabs.Where(t => t == Active && t.IsStartPage && !t.OpenedByPage).Select(t => t.View?.CoreWebView2).OfType<CoreWebView2>().ToList();
        if (targets.Count == 0) return;
        using var _crumb = Breadcrumbs.Scope("start page");

        // Only the sites the person put there with "Add site" (up to ten): the start page is theirs, not a list of their
        // history. (It used to fill the rest with the most visited sites; history stays in History, Ctrl+H.)
        // With "Order by use" on, they come by real use (history's frecency of each site), most used first.
        var top = SitesInOrder().Select(p => new { title = p.Title, url = p.Url, pinned = true }).ToList();
        // The sites (with their icons) only travel when they change or a page has just opened: they are the heavy part.
        var topKey = string.Join("|", top.Select(t => t.title + "@" + t.url + (t.pinned ? "!" : "") + (SiteIcons.DataUri(t.url) is null ? "" : "*")));
        var sendTop = only is not null || topKey != _homeTopKey;
        _homeTopKey = topKey;
        var topWithIcons = sendTop ? top.Select(t => new { t.title, t.url, t.pinned, icon = SiteIcons.DataUri(t.url) }).ToList() : null;

        // "Jump back in": the other tabs of this window, last left first, with their pictures.
        // Websites only: Vireo's own pages (Settings, the reader) are not places to jump back to.
        var recent = _tabs.Where(t => t != Active && !t.IsStartPage && t.Url.StartsWith("http", StringComparison.Ordinal) && !(Uri.TryCreate(t.Url, UriKind.Absolute, out var own) && own.Host == StartHost))
            .OrderByDescending(t => t.HiddenSince ?? DateTime.MinValue).Take(4)
            .Select(t => new { i = _tabs.IndexOf(t), url = t.Url, title = t.DisplayTitle, host = Uri.TryCreate(t.Url, UriKind.Absolute, out var hu) ? hu.Host.Replace("www.", "") : "", icon = SiteIcons.DataUri(t.Url), pic = t.Picture }).ToList();
        // "Continue where you left off": only what really happened, newest first. The video left part-way and the article
        // part-read (Remember places), then the tabs closed in this window, then installed apps not open now. Nothing that is
        // already open in a tab (that is "Jump back in"). Sent only when it changes (the app icons are pictures).
        var cont = ContinueItems();
        var contKey = string.Join("|", cont.Select(c => c.kind + c.url + c.id + c.left + c.progress + (c.icon is null ? "" : "*")));
        var sendCont = only is not null || contKey != _homeContinueKey;
        _homeContinueKey = contKey;
        // "Suggested for now": your habits (by hour, day and what usually comes next), sent only when they change.
        var suggest = HabitSuggestions(targets.Count == 1 ? _tabs.FirstOrDefault(t => t.View?.CoreWebView2 == targets[0]) : null);
        var suggestKey = System.Text.Json.JsonSerializer.Serialize(suggest);
        var sendSuggest = only is not null || suggestKey != _homeSuggestKey;
        _homeSuggestKey = suggestKey;
        var week = BlockDays.Week();
        var (todayAds, todayTrackers) = BlockDays.Today();
        var kinds = BlockDays.WeekKinds();
        var asleep = _tabs.Count(t => t.Life is TabLife.Suspended or TabLife.Discarded);
        var awake = _tabs.Count(t => t != Active && t.Life is TabLife.Background);
        var json = JsonSerializer.Serialize(new
        {
            // Downloads are not on the start page (they are in the toolbar and on Ctrl+J): it is not sent them.
            t = "home", top = topWithIcons, cont = sendCont ? cont : null, suggest = sendSuggest ? suggest : null,
            week, weekTotal = week.Sum(), weekAds = kinds.Ads, weekTrackers = kinds.Trackers, lastWeek = kinds.LastWeek, today = todayAds + todayTrackers, asleep, awake, recent,
            ads = BrowserTab.TotalAds, trackers = BrowserTab.TotalTrackers, found = _tabs.Sum(t => t.Media.Count(m => m.Status == MediaStatus.Ready)),
            engine = SearchEngines.For(_settings.SearchTemplate, _settings)?.Name ?? "Search",
            whatsNew = WhatsNew(),
            privKeys = Shortcuts.Label("private"),
            start = StartExtras(only is not null),
        });
        foreach (var core in targets) try { core.PostWebMessageAsJson(json); } catch { /* going away */ }
    }

    private sealed record ContinueItem(string kind, string title, string meta, string? url, string? id, string? icon, double progress, string left);

    private List<ContinueItem> ContinueItems()
    {
        var items = new List<ContinueItem>();
        if (_private) return items;
        bool Open(string url) => _tabs.Any(t => SameAddress(t.Url, url)) || items.Any(i => i.url is { } u && SameAddress(u, url));
        static bool Web(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host != StartHost; // not Vireo's own pages
        static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : "";
        if (_settings.RememberPlaces && Places is { } places)
            foreach (var p in places.Recent(12))
            {
                if (items.Count >= 4) break;
                if (!Web(p.Url) || Open(p.Url)) continue;
                var title = p.Title.Length > 0 && !Habits.LooksLikeAddress(p.Title) ? p.Title : Host(p.Url);
                if (p.Video > 0 && p.Duration > 0)
                {
                    var left = TimeSpan.FromSeconds(Math.Max(0, p.Duration - p.Video));
                    var leftText = left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00} left" : $"{left.Minutes}:{left.Seconds:00} left";
                    items.Add(new("video", title, Host(p.Url), p.Url, null, SiteIcons.DataUri(p.Url), Math.Round(p.Video / p.Duration, 3), leftText));
                }
                else items.Add(new("article", title, Host(p.Url), p.Url, null, SiteIcons.DataUri(p.Url), 0, "Reading"));
            }
        foreach (var c in _recentlyClosed)
        {
            if (items.Count >= 4) break;
            if (c.Window is not null || !Web(c.Url) || Open(c.Url)) continue;
            items.Add(new("closed", ReadableTitle(c.Url, c.Title), Host(c.Url), c.Url, null, SiteIcons.DataUri(c.Url), 0, "Closed tab"));
        }
        if (items.Count < 4)
            foreach (var a in Profile.Apps.All().Where(a => a.Installed && AppWindowFor(a.Id, a.Profile) is null))
            {
                if (items.Count >= 4) break;
                items.Add(new("app", a.Name, Host(a.Url), null, a.Id, AppIconUri(a), 0, "App"));
            }
        return items;
    }

    /// <summary>An installed app's icon as a picture the start page can show (read once per app).</summary>
    private static string? AppIconUri(WebApp app)
    {
        var id = app.Profile + "/" + app.Id;
        if (s_appIconUris.TryGetValue(id, out var known)) return known;
        try
        {
            var path = Core.ProfileContext.Get(app.Profile).Apps.PngPath(app.Id);
            var uri = System.IO.File.Exists(path) ? "data:image/png;base64," + Convert.ToBase64String(System.IO.File.ReadAllBytes(path)) : null;
            if (uri is not null) s_appIconUris[id] = uri;
            return uri;
        }
        catch { return null; }
    }

    /// <summary>
    /// "What's new", once after an update that has no page of its own (a patch; see MainWindow.WhatsNew.cs): this version's
    /// three biggest points, from its notes, built into Vireo. A fresh install has nothing to tell; private windows never show it.
    /// </summary>
    private object? WhatsNew()
    {
        var version = Updater.Label(Updater.Current);
        if (_private || _settings.WhatsNewSeen == version) return null;
        if (WhatsNewPageDue) return null; // the page tells it (and marks it seen)
        var updatedInTest = SelfTesting && _settings.WhatsNewSeen.Length > 0; // the self-test plays an update by naming an older version
        if (!updatedInTest && (_settings.IsNew || _settings.WhatsNewSeen.Length == 0 && WelcomeIsDue)) { _settings.WhatsNewSeen = version; _settings.Commit(); return null; }
        // This computer's part of the notes only (the phone's is on the phone; GitHub's release page has both).
        var notes = ReleaseNotes.Parse(ReleaseNotes.Bundled(), ReleaseNotes.Platform.Desktop);
        var points = ReleaseNotes.Highlights(notes, 3);
        return points.Count == 0 ? null : new { version, points, all = ReleaseNotes.ToHtml(notes) };
    }

    private static string SiteName(HistoryEntry h)
    {
        var host = Uri.TryCreate(h.Url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : h.Url;
        var title = h.Title.Split([" - ", " | ", " — ", " · "], StringSplitOptions.None)[0].Trim();
        return title.Length is > 0 and < 24 ? title : host;
    }

    /// <summary>
    /// The start page's "Download from a link": a stream or a video page is read and its best quality saved (joined into one
    /// file when picture and sound come apart); anything else is downloaded as a file.
    /// </summary>
    internal async Task<(bool Ok, string Text)> QuickDownloadAsync(string text)
    {
        var raw = text.Trim().Trim('"');
        if (!Uri.TryCreate(raw.Contains("://") ? raw : "https://" + raw, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.Host.Contains('.') && uri.Host != "localhost" && !System.Net.IPAddress.TryParse(uri.Host, out _))
            return (false, "That does not look like a web address.");
        if (Active is not { View.CoreWebView2: { } core } tab) return (false, "Open a tab first.");
        var url = uri.ToString();
        var videoId = YouTube.VideoId(url);
        var ext = MediaClassifier.Extension(url);
        MediaKind? kind = videoId is not null ? MediaKind.YouTube
            : ext == "m3u8" || url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) ? MediaKind.Hls
            : ext == "mpd" || url.Contains(".mpd", StringComparison.OrdinalIgnoreCase) ? MediaKind.Dash : null;

        if (kind is null)
        {
            // A file host's share page (pixeldrain.com/u/...) is downloaded from its direct address.
            var item = Downloads.Add(new DownloadRequest(FileHosts.DirectAddress(uri) ?? url, null, null, core.Settings.UserAgent, null), out var continued);
            if (continued) return (true, $"Already on the list: {item.FileName} carries on from where it stopped.");
            ShowToast("Downloading", uri.Host, ShowDownloads);
            return (true, $"Downloading from {uri.Host}…");
        }

        var media = AddMedia(tab, core, new DetectedMedia { Url = kind == MediaKind.YouTube ? $"https://www.youtube.com/watch?v={videoId}" : url, Kind = kind.Value, VideoKey = videoId, Title = uri.Host, Referer = "" });
        if (media is null) return (false, "That link is already on the list in the Media panel.");
        for (var i = 0; i < 300 && media.Status == MediaStatus.Probing; i++) await Task.Delay(100);
        switch (media.Status)
        {
            case MediaStatus.Protected: return (false, "This video is protected (DRM). Vireo does not download protected video.");
            case MediaStatus.Failed: return (false, media.Error ?? "The link could not be read.");
            case MediaStatus.Probing: return (false, "The link took too long to answer.");
        }
        var best = media.Choices.FirstOrDefault(c => !c.AudioOnly) ?? media.Choices.FirstOrDefault();
        if (best is null) return (false, "Nothing to download was found at that link.");
        await StartChoiceAsync(tab, media, best);
        return (true, $"Downloading {best.Label}{(media.Live ? " (recording live)" : "")}: {(media.Title.Length > 0 ? media.Title : uri.Host)}");
    }
}
