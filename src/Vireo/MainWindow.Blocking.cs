using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;
using Vireo.Blocking;
using Vireo.Controls;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Ad and tracker blocking: every request is checked before it leaves, and leftover ad boxes are hidden.
public partial class MainWindow
{
    // One filter engine for every window (it is the biggest thing Vireo keeps in memory).
    private static volatile FilterEngine _filters = new();
    private static FilterLists? _lists;
    private static string _builtIn = "";
    private static bool s_blockingStarted;

    public FilterEngine Filters => _filters;
    internal static string FilterStatus { get; private set; } = "Loading filters…";

    /// <summary>Runs in the page at the start of every top-level document. It reports the class and id names the page uses, and applies the style rules sent back.</summary>
    private const string CosmeticScript = """
        (() => {
          if (window.__vireoCos || window !== window.top) return;
          window.__vireoCos = true;
          const wv = window.chrome && window.chrome.webview;
          if (!wv) return;
          // A constructable stylesheet: strict style policies cannot block it the way they block <style> elements.
          const apply = css => {
            if (!css) return;
            const sheet = new CSSStyleSheet();
            sheet.replaceSync(css);
            document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
          };
          wv.addEventListener('message', e => { if (e.data && e.data.t === 'css') apply(e.data.css); });
          const seen = new Set(); let timer;
          const scan = () => {
            const c = [], i = [];
            for (const el of document.querySelectorAll('[class],[id]')) {
              if (el.id && !seen.has('#' + el.id)) { seen.add('#' + el.id); i.push(el.id); }
              if (el.classList) for (const k of el.classList) if (!seen.has('.' + k)) { seen.add('.' + k); c.push(k); }
            }
            if (c.length || i.length) wv.postMessage({ t: 'names', c: c.slice(0, 1500), i: i.slice(0, 1500) });
          };
          wv.postMessage({ t: 'hello' });
          document.addEventListener('DOMContentLoaded', () => {
            scan();
            new MutationObserver(() => { clearTimeout(timer); timer = setTimeout(scan, 300); })
              .observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['class', 'id'] });
          });
        })();
        """;

    /// <summary>For the site survey only: each request the blocker stops.</summary>
    internal static Action<string>? BlockedLog;

    /// <summary>
    /// How a refused request is answered: as a failed connection, the way an ad blocker's refusal looks in other browsers. A plain
    /// "403" would be an answer, and pages (and ad scripts checking whether they got through) would see the request succeed.
    /// A redirect to about:blank is one the engine refuses to follow, which ends the request with a network error.
    /// </summary>
    private CoreWebView2WebResourceResponse BlockedResponse() =>
        _env!.CreateWebResourceResponse(null, 307, "Blocked", "Location: about:blank\r\nCache-Control: no-store");

    /// <summary>Blocked this many times on one page, an address is answered slowly from then on (see <see cref="SlowRefusal"/>).</summary>
    internal const int RepeatsBeforeSlowRefusal = 3;

    /// <summary>
    /// How long to hold back the refusal of an address a page keeps asking for: a quarter of a second more each time, up to five.
    /// Some ad code retries a refused request at once, for ever: on one news site a single ad configuration file was asked for
    /// 71,000 times in four minutes, about 300 a second. That load on the page engine can make Vireo's own window stop answering
    /// (the engine's window sits inside Vireo's, and Windows links their input). Refused slowly, the loop runs a few times a
    /// minute instead; the ad still never loads, and to the page it is still a failed connection.
    /// </summary>
    internal static TimeSpan SlowRefusal(int times) => TimeSpan.FromMilliseconds(Math.Min(5000, 250 * Math.Max(1, times - RepeatsBeforeSlowRefusal)));

    internal bool CommunityListsReady => _filters.BlockedHostCount > 50000;

    private void StartBlocking()
    {
        _settings.Changed += ApplyEngineSettings;
        if (s_blockingStarted) return; // the lists are already loaded (or loading) for an earlier window
        s_blockingStarted = true;
        _lists = new FilterLists(Path.Combine(_dataFolder, "filters"));
        _builtIn = ReadBuiltIn();
        _guardScript = ReadAsset("guard.js");
        // Vireo's own small list at once; the community lists (about 250,000 rules, a quarter of a second or more to read)
        // are built away from the window's thread, so starting never freezes it. The first page waits for them (see
        // FiltersReady), so nothing loads before the full lists apply.
        _filters = FilterLists.Build(_builtIn, []);
        FilterStatus = Describe();
        _settings.Changed += OnBlockingSettingsChanged;
        _ = Task.Run(async () =>
        {
            try
            {
                if (_settings.UseCommunityLists)
                {
                    // The copy already on disk first (quick), then a fresh download when it is due (it can take a while).
                    var built = Rebuild();
                    await Dispatcher.InvokeAsync(() => { _filters = built; FilterStatus = Describe(); foreach (var w in EveryWindow) w.UpdateShield(); });
                    s_filtersReady.TrySetResult();
                    var extrasFresh = await RefreshExtrasAsync();
                    if ((_lists.NeedsUpdate(TimeSpan.FromDays(4)) && await _lists.UpdateAsync()) || extrasFresh)
                    {
                        var fresh = Rebuild();
                        _ = Dispatcher.InvokeAsync(() => { _filters = fresh; FilterStatus = Describe(); foreach (var w in EveryWindow) w.UpdateShield(); });
                        _settings.ListsUpdatedAt = DateTime.Now;
                    }
                }
            }
            finally { s_filtersReady.TrySetResult(); }
        });
    }

    private static readonly TaskCompletionSource s_filtersReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The blocking lists are in place (at most a couple of seconds after start, never longer than the wait given).</summary>
    internal static Task FiltersReady(TimeSpan atMost) => Task.WhenAny(s_filtersReady.Task, Task.Delay(atMost));

    private static string _guardScript = "";

    private static string ReadAsset(string name)
    {
        try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", name)); } catch { return ""; }
    }

    private static string ReadBuiltIn()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "filters", "vireo-core.txt");
        try { return File.ReadAllText(path); } catch { return ""; }
    }

    private static readonly List<string> _extraRules = [];

    /// <summary>Adds rules of the person's own (or a test's). They survive list refreshes.</summary>
    internal void AddFilterRules(string rules)
    {
        _extraRules.Add(rules);
        _filters.AddList(rules);
    }

    private FilterEngine Rebuild()
    {
        var engine = FilterLists.Build(_builtIn, _settings.UseCommunityLists && _lists is not null ? _lists.LoadCached() : []);
        // Cookie notices (on unless switched off) and other nags (off unless switched on): the copies on disk.
        if (_settings.UseCommunityLists && _lists is not null)
            foreach (var extra in ExtraLists.Wanted(_settings.HideCookieNotices, _settings.HideAnnoyances))
                if (ExtraLists.Cached(_lists.Folder, extra) is { } text) engine.AddList(text);
        foreach (var r in _extraRules.ToArray()) engine.AddList(r);
        return engine;
    }

    /// <summary>Downloads the extra lists switched on that are a day old or missing. True when one was fetched.</summary>
    private async Task<bool> RefreshExtrasAsync()
    {
        if (!_settings.UseCommunityLists || _lists is null) return false;
        var fetched = false;
        foreach (var extra in ExtraLists.Wanted(_settings.HideCookieNotices, _settings.HideAnnoyances))
            if (ExtraLists.Due(_lists.Folder, extra) && await ExtraLists.GetAsync(_lists.Folder, extra, force: false) is not null) fetched = true;
        return fetched;
    }

    private string Describe() => $"{_filters.RuleCount:N0} rules" + (_settings.UseCommunityLists ? (_lists?.LastUpdated is { } d ? $" · lists updated {Format.When(d)}" : " · community lists not downloaded yet") : " · built-in list only");

    private static (bool Community, bool Cookies, bool Annoyances) _lastLists;
    private void OnBlockingSettingsChanged()
    {
        UpdateYouTubeAdsEverywhere();
        var now = (_settings.UseCommunityLists, _settings.HideCookieNotices, _settings.HideAnnoyances);
        if (now == _lastLists && _lists is not null) { UpdateShield(); return; }
        _lastLists = now;
        Task.Run(async () =>
        {
            if (_settings.UseCommunityLists && _lists!.NeedsUpdate(TimeSpan.FromDays(4))) await _lists.UpdateAsync();
            await RefreshExtrasAsync();
            var built = Rebuild();
            _ = Dispatcher.InvokeAsync(() => { _filters = built; FilterStatus = Describe(); UpdateShield(); });
        });
        UpdateShield();
    }

    // ---- Per tab ----

    private static ResourceType TypeOf(CoreWebView2WebResourceContext c) => c switch
    {
        CoreWebView2WebResourceContext.Script => ResourceType.Script,
        CoreWebView2WebResourceContext.Image => ResourceType.Image,
        CoreWebView2WebResourceContext.Stylesheet => ResourceType.Stylesheet,
        CoreWebView2WebResourceContext.Font => ResourceType.Font,
        CoreWebView2WebResourceContext.Media => ResourceType.Media,
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch => ResourceType.XmlHttpRequest,
        CoreWebView2WebResourceContext.Ping => ResourceType.Ping,
        CoreWebView2WebResourceContext.Websocket => ResourceType.WebSocket,
        _ => ResourceType.Other,
    };

    private void AttachBlocking(BrowserTab tab, CoreWebView2 core)
    {
        // One filter for everything; the page's own load is skipped in the handler (a blocker never stops you opening a site).
        // Every source: pages and their frames, and also service and shared workers (players and ads both use them).
        try { core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All); }
        catch { core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All); }

        core.WebResourceRequested += (_, e) =>
        {
            using var _crumb = Breadcrumbs.Scope("checking a request");
            var uri = e.Request.Uri;
            // Who asked for it is only worth knowing for video and audio (a page makes hundreds of other requests).
            if (uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) && Media.MediaClassifier.LooksLikeMediaUrl(uri))
            {
                try
                {
                    string? refVal = e.Request.Headers.Contains("Referer") ? e.Request.Headers.GetHeader("Referer") : null;
                    if (!string.IsNullOrWhiteSpace(refVal)) tab.RememberReferer(uri, refVal);
                    // Workers' answers never reach the response event: the request is all there is to go on.
                    if (e.RequestedSourceKind is CoreWebView2WebResourceRequestSourceKinds.ServiceWorker or CoreWebView2WebResourceRequestSourceKinds.SharedWorker)
                        (tab.Owner ?? this).OnWorkerRequest(tab, core, uri, refVal);
                }
                catch { }
            }
            // What a <video>/<audio> element loads is media, whatever its answer will call itself. (Download tools generally work this way.)
            if (e.ResourceContext == CoreWebView2WebResourceContext.Media && uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) && tab.MediaElementRequests.Count < 500)
                tab.MediaElementRequests.TryAdd(uri, 0);
            if (e.ResourceContext == CoreWebView2WebResourceContext.Document || !_settings.BlockAds) return;
            if (!uri.StartsWith("http", StringComparison.Ordinal)) return;
            // Never the video itself: what a <video> loads, and stream playlists, are what people come for. Adverts in players
            // are stopped one step earlier, at the ad server's script and XML requests.
            if (e.ResourceContext == CoreWebView2WebResourceContext.Media || uri.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || uri.Contains(".mpd", StringComparison.OrdinalIgnoreCase)) return;
            var top = core.Source;
            if (IsAllowedSite(top)) return;
            var verdict = _filters.Check(uri, top, TypeOf(e.ResourceContext));
            if (!verdict.Block) return;
            var times = tab.BlockedAgain(uri);
            if (times > RepeatsBeforeSlowRefusal)
            {
                // A script retrying in a loop: refused all the same, but only after a growing pause (see SlowRefusal).
                var deferral = e.GetDeferral();
                var args = e;
                _ = Task.Delay(SlowRefusal(times)).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
                {
                    try { args.Response = BlockedResponse(); } catch { /* the page went away meanwhile */ }
                    finally { try { deferral.Complete(); } catch { } }
                }), TaskScheduler.Default);
            }
            else e.Response = BlockedResponse();
            BlockedLog?.Invoke($"BLOCKED {e.ResourceContext} {uri}");
            // Counted, and the toolbar told, only when it is a new address; and the toolbar at most a few times a second.
            if (tab.CountBlocked(uri, HostOnly(uri), verdict.Category) && tab.Owner is { } owner && tab == owner.Active) owner.QueueShieldUpdate();
        };

        core.NavigationStarting += (_, e) =>
        {
            tab.ResetBlocked();
            tab.Readable = false;
            if (tab.Owner is { } owner && tab == owner.Active) { owner.UpdateShield(); owner.UpdateReaderButton(); }
        };

        core.AddScriptToExecuteOnDocumentCreatedAsync(CosmeticScript);
        if (_guardScript.Length > 0 && Environment.GetEnvironmentVariable("VIREO_NOGUARD") != "1") _ = core.AddScriptToExecuteOnDocumentCreatedAsync(_guardScript);
        if (ReaderDocScript.Length > 0) _ = core.AddScriptToExecuteOnDocumentCreatedAsync(ReaderDocScript); // is it an article? (the page says so itself)
        core.Settings.AreDefaultScriptDialogsEnabled = false; // Vireo draws them (the event is only raised when the engine's own are off)
        core.ScriptDialogOpening += (_, e) => (tab.Owner ?? this).OnScriptDialog(tab, e);
        core.PermissionRequested += (_, e) => (tab.Owner ?? this).OnPermission(tab, core, e);
        core.NavigationStarting += (_, e) => (tab.Owner ?? this).OnPageRedirect(tab, core, e);
        core.WebMessageReceived += (_, e) => (tab.Owner ?? this).OnPageMessage(tab, core, e);
    }

    // ---- Pages that misbehave ----

    /// <summary>
    /// alert(), confirm(), prompt() and "leave this page?" are drawn by Vireo. After a couple of boxes in a short time a page
    /// is not allowed to show more (it is nearly always a trap or a loop): further ones are answered "OK" / "no" without being shown.
    /// </summary>
    private void OnScriptDialog(BrowserTab tab, CoreWebView2ScriptDialogOpeningEventArgs e)
    {
        var leaving = e.Kind == CoreWebView2ScriptDialogKind.Beforeunload;
        if (!leaving && _settings.BlockPopups)
        {
            var now = DateTime.UtcNow;
            if (now - tab.DialogWindowStart > TimeSpan.FromSeconds(15)) { tab.DialogWindowStart = now; tab.DialogCount = 0; }
            tab.DialogCount++;
            if (tab.DialogCount > 2)
            {
                tab.DialogsSuppressed++;
                if (tab.DialogCount == 3) ShowToast("Message boxes blocked", HostOnly(tab.Url), null);
                if (e.Kind == CoreWebView2ScriptDialogKind.Alert) e.Accept(); // an alert has no answer to give; the others are answered "no"
                return;
            }
        }
        if (SelfTesting) { e.Accept(); return; }

        var deferral = e.GetDeferral();
        var origin = HostOnly(tab.Url);
        var kind = e.Kind;
        var message = e.Message;
        var preset = e.DefaultText;
        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                var box = new ScriptDialogWindow(DialogOwner, origin, kind, message, preset);
                box.ShowDialog();
                if (box.Accepted)
                {
                    if (kind == CoreWebView2ScriptDialogKind.Prompt) e.ResultText = box.Text;
                    e.Accept();
                }
            }
            catch { /* the page went away while the box was open */ }
            finally { deferral.Complete(); }
        });
    }

    /// <summary>Notifications are asked for by far too many pages and Vireo has no place to show them: they are refused.</summary>
    private void OnPermission(BrowserTab tab, CoreWebView2 core, CoreWebView2PermissionRequestedEventArgs e) => DecidePermission(tab, core, e);

    /// <summary>A page sending you somewhere else by itself (not because you clicked), to an address the lists know as an ad, is stopped.</summary>
    private void OnPageRedirect(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!_settings.BlockAds || !BlockPopupsOn(core.Source) || e.IsUserInitiated || IsAllowedSite(core.Source)) return;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var to) || to.Scheme is not ("http" or "https")) return;
        if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var from) || from.Scheme is not ("http" or "https")) return; // the first page of a tab
        if (FilterEngine.SameSite(from.Host, to.Host)) return;
        var verdict = _filters.Check(e.Uri, core.Source, ResourceType.Document);
        if (!verdict.Block) return;
        e.Cancel = true;
        RecordPopupBlocked(tab, e.Uri);
    }

    internal void RecordPopupBlocked(BrowserTab tab, string uri)
    {
        if (tab.CountBlocked(uri, HostOnly(uri), 0) && tab == Active) QueueShieldUpdate();
    }

    private static string HostOnly(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    private bool IsAllowedSite(string url)
    {
        if (_settings.AdAllowSites.Count == 0) return false;
        var host = HostOnly(url);
        return _settings.AdAllowSites.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
    }

    private void OnPageMessage(BrowserTab tab, CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs e, CoreWebView2Frame? frame = null)
    {
        using var _crumb = Breadcrumbs.Scope("a message from a page");
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.GetProperty("t").GetString() ?? "";
            if (type is "reader-hello" or "reader-close" && OnReaderMessage(tab, core, type)) return;
            if (type == "bg-link") { OnBackgroundClickMessage(root); return; }
            if (type == "mem") { if (frame is null) OnMemMessage(tab, root); return; }
            if (type == "cap") { OnCaptureMessage(tab, frame, root); return; }
            if (type == "docpip" && frame is null)
            {
                static double N(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
                tab.PipAsked = (DateTime.UtcNow, N(root, "w"), N(root, "h"));
                return;
            }
            if (type == "readerable" && frame is null) { OnReaderable(tab, root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True); return; }
            if (type == "guard-hello")
            {
                var json = JsonSerializer.Serialize(new { t = "guard-config", on = _settings.BlockPopups });
                try { if (frame is not null) frame.PostWebMessageAsJson(json); else core.PostWebMessageAsJson(json); } catch { /* going away */ }
                return;
            }
            if (type == "popup-blocked")
            {
                if (_settings.BlockPopups) RecordPopupBlocked(tab, root.GetProperty("url").GetString() ?? "");
                return;
            }
            if (type == "http-continue")
            {
                HandleContinueHttp(core, root.GetProperty("u").GetString() ?? "");
                return;
            }
            // The welcome page's buttons change settings: only Vireo's own welcome document, in the top frame, is heard.
            if (type.StartsWith("welcome-", StringComparison.Ordinal))
            {
                if (frame is null && IsWelcomeAddress(e.Source)) HandleWelcomeMessage(tab, core, root, type);
                return;
            }
            if (HandleHomeMessage(tab, core, root, type)) return;
            if (OnYouTubeAdMessage(tab, core, type, root)) return;
            if (type == "search" && Uri.TryCreate(core.Source, UriKind.Absolute, out var from) && from.Host == StartHost)
            {
                NavigateActive(root.GetProperty("q").GetString() ?? "");
                return;
            }
            if (OnMediaMessage(tab, core, frame, root, type)) return;
            if (!_settings.BlockAds || IsAllowedSite(core.Source)) return;
            var host = HostOnly(core.Source);
            string css;
            switch (root.GetProperty("t").GetString())
            {
                case "hello":
                    css = _filters.CosmeticCss(host);
                    break;
                case "names":
                    var classes = root.GetProperty("c").EnumerateArray().Select(x => x.GetString() ?? "").Take(1500);
                    var ids = root.GetProperty("i").EnumerateArray().Select(x => x.GetString() ?? "").Take(1500);
                    css = _filters.CssForNames(classes, ids, host);
                    break;
                default: return;
            }
            if (css.Length > 0)
            {
                var cssJson = JsonSerializer.Serialize(new { t = "css", css });
                if (frame != null)
                {
                    try { frame.PostWebMessageAsJson(cssJson); } catch { }
                }
                else
                {
                    try { core.PostWebMessageAsJson(cssJson); } catch { }
                }
            }
        }
        catch { /* a page can send anything; ignore what we do not understand */ }
    }

    // ---- The shield on the toolbar ----

    private int _shownCount = -1;

    private bool _shieldQueued;

    /// <summary>
    /// The shield's number is redrawn at most four times a second, however many requests are blocked. (A busy page can block
    /// hundreds a second; redrawing for each flooded the window's thread and made the toolbar shake.)
    /// </summary>
    internal void QueueShieldUpdate()
    {
        if (_shieldQueued) return;
        _shieldQueued = true;
        _ = Task.Delay(250).ContinueWith(_ => Dispatcher.BeginInvoke(() => { _shieldQueued = false; UpdateShield(); }, System.Windows.Threading.DispatcherPriority.Background));
    }

    internal void UpdateShield()
    {
        var tab = Active;
        var on = _settings.BlockAds && tab is not null && !IsAllowedSite(tab.Url);
        var count = on ? tab!.Blocked : 0;
        var b = _bar;
        b.Blocked = count;
        b.ShieldOff = !on;
        b.ShieldTip = !_settings.BlockAds ? "Blocking is off" : on ? $"{count} blocked on this page" : "Blocking is off for this site";
        QueueToolbar();
        // A small pop when the number first appears on a page; never on every increase (that made it bounce).
        if (_shownCount <= 0 && count > 0) Shell.Post("pop", new { id = "shield-count" });
        _shownCount = count;
    }

    internal int ActiveBlocked => Active?.Blocked ?? 0;
    internal string ShieldText => _bar.Blocked > 0 ? (_bar.Blocked > 999 ? "999+" : _bar.Blocked.ToString()) : "";

    internal void ShowShield()
    {
        _allBlockedHosts = false;
        OpenPanel("Privacy", PrivacyPanelBody);
    }

    private bool _allBlockedHosts;

    /// <summary>
    /// The Privacy panel: this page's count (the number first, teal while blocking works), what it was, one bar for ads then
    /// trackers and this site's switch, in one card; the sites most blocked here, each with its share behind it; then
    /// blocking everywhere.
    /// </summary>
    private IEnumerable<UiNode?> PrivacyPanelBody(Ui ui)
    {
        var tab = Active;
        var host = tab is null ? "" : HostOnly(tab.Url);
        var site = FilterEngine.SiteOf(host);
        var hasSite = host.Length > 0 && !tab!.IsStartPage;
        var allowed = hasSite && IsAllowedSite(tab!.Url);
        var blocked = tab?.Blocked ?? 0;

        var sum = ui.Stack(
            ui.Across(
                ui.Text(blocked.ToString("N0"), 44, 600, blocked > 0 && !allowed ? "Accent" : "Text2", wrap: false).With("tabular", true).With("lh", 44).Margin(0, 0, 12, 0),
                ui.Stack(
                    ui.Text(blocked > 0 ? "blocked on this page" : "Nothing blocked on this page", 14, 500),
                    ui.Text(blocked > 0 ? $"{Plural(tab!.BlockedAds, "ad")}, {Plural(tab.BlockedTrackers, "tracker")}" : "Nothing has tried yet", 12, color: "Text2").Margin(0, 2, 0, 0)).Margin(0, 0, 0, 7))
                .With("align", "flex-end"),
            blocked > 0 ? new UiNode("split").With("a", tab!.BlockedAds).With("b", tab.BlockedTrackers).With("dim", allowed ? true : null).Margin(0, 14, 0, 0) : null).Margin(16, 14, 16, 16);
        var top = new List<UiNode?> { sum };
        if (hasSite)
            top.Add(ui.Row($"Block on {site}", allowed ? "Blocking is off here" : "Turn off if the site breaks", ui.Switch(!allowed, on =>
            {
                _settings.AdAllowSites.RemoveAll(d => d == site);
                if (!on) _settings.AdAllowSites.Add(site);
                _settings.Commit();
                tab!.View?.CoreWebView2?.Reload();
                UpdateShield();
                RefreshPanel("Privacy");
            })));
        var page = new List<UiNode?> { ui.Card([.. top]) };

        if (blocked > 0 && tab!.BlockedHosts.Count > 0)
        {
            // Each site's share of this page's total as a bar behind its row; five, then all on request.
            page.Add(ui.Heading("Most blocked here"));
            var hosts = tab.BlockedHosts.OrderByDescending(kv => kv.Value).ToList();
            var total = Math.Max(1, hosts.Sum(kv => kv.Value));
            var rows = new List<UiNode?>();
            foreach (var (h, count) in hosts.Take(_allBlockedHosts ? 50 : 5))
            {
                var hs = FilterEngine.SiteOf(h);
                var sub = h.Length > hs.Length && h.EndsWith(hs, StringComparison.OrdinalIgnoreCase) ? h[..^hs.Length] : "";
                if (sub.Length > 26) sub = "\u2026" + sub[^25..];
                rows.Add(new UiNode("share").With("sub", sub).With("site", hs.Length > 0 ? hs : h).With("count", count.ToString("N0")).With("share", (double)count / total).With("light", App.LightLook ? true : null));
            }
            if (hosts.Count > 5 && !_allBlockedHosts)
                rows.Add(ui.Button($"Show all {hosts.Count}", () => { _allBlockedHosts = true; RefreshPanel("Privacy"); }, "ghost").With("h", 40).With("self", "stretch"));
            page.Add(ui.Card([.. rows]));
        }

        page.Add(ui.Heading("Everywhere"));
        page.Add(BlockingCard(ui));
        yield return ui.Scroll([.. page]).Padding(12, 0, 12, 28);
    }

    private bool _listsUpdating;

    /// <summary>Blocking everywhere (the Privacy panel, and Settings): the switches, and the lists with their Update button.</summary>
    private UiNode BlockingCard(Ui ui) => ui.Card(
        ui.Row("Block ads and trackers", "Before they load; leftover boxes hidden.", ui.Switch(_settings.BlockAds, on => { _settings.BlockAds = on; _settings.Commit(); UpdateShield(); })),
        ui.Row("Block pop-up windows", "Unwanted new windows and tabs.", ui.Switch(_settings.BlockPopups, on => { _settings.BlockPopups = on; _settings.Commit(); })),
        ui.Row("Use the community lists", "Far more coverage, a little more memory.", ui.Switch(_settings.UseCommunityLists, on => { _settings.UseCommunityLists = on; _settings.Commit(); })),
        // The same two choices as on the phone (they use the community lists' cookie and nag lists).
        ui.Row("Hide cookie notices", "The \"we use cookies\" boxes.", ui.Switch(_settings.HideCookieNotices, on => { _settings.HideCookieNotices = on; _settings.Commit(); })),
        ui.Row("Hide nags", "\"Get our app\" bars and pop-overs.", ui.Switch(_settings.HideAnnoyances, on => { _settings.HideAnnoyances = on; _settings.Commit(); })),
        // The one place the rule count shows: where the lists are updated.
        ui.Row("Filter lists", FilterStatus, ui.Button(_listsUpdating ? "Updating\u2026" : "Update now", async () =>
        {
            if (_listsUpdating) return;
            _listsUpdating = true;
            RefreshPanel("Privacy");
            try
            {
                await Task.Run(async () => { if (_lists is not null) await _lists.UpdateAsync(); });
                _settings.UseCommunityLists = true;
                _settings.ListsUpdatedAt = DateTime.Now;
                _settings.Commit();
                _filters = await Task.Run(Rebuild);
                FilterStatus = Describe();
            }
            catch (Exception e) { App.Log("filter lists update", e); }
            finally { _listsUpdating = false; }
            RefreshPanel("Privacy");
        }, disabled: _listsUpdating)));

    /// <summary>Blocking everywhere (Settings and the Privacy panel): the switches, and the lists with their Update button.</summary>
    private Border BlockingCard()
    {
        var children = new List<UIElement>();
        children.Add(UiKit.Card(
            UiKit.Row("Block ads and trackers", "Before they load; leftover boxes hidden.", UiKit.Switch(_settings.BlockAds, on => { _settings.BlockAds = on; _settings.Commit(); UpdateShield(); })),
            UiKit.Row("Block pop-up windows", "Unwanted new windows and tabs.", UiKit.Switch(_settings.BlockPopups, on => { _settings.BlockPopups = on; _settings.Commit(); })),
            UiKit.Row("Use the community lists", "Far more coverage, a little more memory.", UiKit.Switch(_settings.UseCommunityLists, on => { _settings.UseCommunityLists = on; _settings.Commit(); })),
            // The same two choices as on the phone (they use the community lists' cookie and nag lists).
            UiKit.Row("Hide cookie notices", "The \"we use cookies\" boxes.", UiKit.Switch(_settings.HideCookieNotices, on => { _settings.HideCookieNotices = on; _settings.Commit(); })),
            UiKit.Row("Hide nags", "\"Get our app\" bars and pop-overs.", UiKit.Switch(_settings.HideAnnoyances, on => { _settings.HideAnnoyances = on; _settings.Commit(); })),
            // The one place the rule count shows: where the lists are updated.
            UiKit.Row("Filter lists", FilterStatus, new Button { Style = (Style)Look("SecondaryButton"), Content = "Update now", Tag = "update" })));
        if (UiKit.FindTagged<Button>(children[^1], "update") is { } update)
            update.Click += async (_, _) =>
            {
                update.Content = "Updating…";
                update.IsEnabled = false;
                await Task.Run(async () => { if (_lists is not null) await _lists.UpdateAsync(); });
                _settings.UseCommunityLists = true;
                _settings.ListsUpdatedAt = DateTime.Now;
                _settings.Commit();
                _filters = await Task.Run(Rebuild);
                FilterStatus = Describe();
                RefreshPanel("Privacy");
            };

        return (Border)children[^1];
    }

    private static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";

    /// <summary>One 4 px bar: ads (teal), then trackers (the same teal, lighter), on the track colour.</summary>
    private static Grid SplitBar(int ads, int trackers, bool dim)
    {
        var bar = new Grid { Height = 4, Margin = new Thickness(0, 14, 0, 0), Opacity = dim ? 0.3 : 1 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(ads, 0.0001), GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(trackers, 0.0001), GridUnitType.Star) });
        bar.Children.Add(new Border { Background = UiKit.Brush("Accent"), CornerRadius = new CornerRadius(2, 0, 0, 2), Margin = new Thickness(0, 0, trackers > 0 ? 1 : 0, 0) });
        if (trackers == 0) ((Border)bar.Children[0]).CornerRadius = new CornerRadius(2);
        var t = new Border { Background = UiKit.Brush("Accent"), Opacity = 0.45, CornerRadius = new CornerRadius(0, 2, 2, 0), Margin = new Thickness(ads > 0 ? 1 : 0, 0, 0, 0) };
        Grid.SetColumn(t, 1);
        bar.Children.Add(t);
        return bar;
    }

    /// <summary>A blocked address with its share of the page's total behind it; the site's own name in full, the rest cut from the left.</summary>
    private static Grid ShareRow(string host, int count, int total, double top, double bottom)
    {
        var row = new Grid { MinHeight = 44 };
        var share = new Grid();
        share.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star) });
        share.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, total - count), GridUnitType.Star) });
        // The bar keeps to the row's own corners (the card rounds its ends), and rounds its right end only when it is full.
        var full = count >= total;
        share.Children.Add(new Border { Background = UiKit.Brush("Accent"), Opacity = App.LightLook ? 0.2 : 0.14, CornerRadius = new CornerRadius(top, full ? top : 0, full ? bottom : 0, bottom) });
        row.Children.Add(share);
        var site = FilterEngine.SiteOf(host);
        var sub = host.Length > site.Length && host.EndsWith(site, StringComparison.OrdinalIgnoreCase) ? host[..^site.Length] : "";
        if (sub.Length > 26) sub = "…" + sub[^25..];
        var words = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 56, 0), FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        if (sub.Length > 0) words.Inlines.Add(new System.Windows.Documents.Run(sub) { Foreground = UiKit.Brush("Text2") });
        words.Inlines.Add(new System.Windows.Documents.Run(site.Length > 0 ? site : host) { FontWeight = FontWeights.Medium });
        row.Children.Add(words);
        var n = new TextBlock { Text = count.ToString("N0"), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        System.Windows.Documents.Typography.SetNumeralAlignment(n, FontNumeralAlignment.Tabular);
        row.Children.Add(n);
        return row;
    }
}
