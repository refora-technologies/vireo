using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Web.WebView2.Core;
using Vireo.Blocking;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The page card (the Classic layout's "page info"): a click on the shield in the address field shows the site, whether
/// the connection is secure, blocking with this page's count, its pop-ups, what it may use (camera, microphone, location,
/// notifications, remembered per site), its cookies with Clear, and the way to the blocking details and every setting.
/// </summary>
public partial class MainWindow
{
    private bool _pageInfoOpen;
    private int _pageInfoRun;
    private Dictionary<string, Action<System.Text.Json.JsonElement>> _pageInfoUse = [];

    internal bool PageInfoShowing => _pageInfoOpen;
    internal bool PageInfoOpen => _pageInfoOpen;
    internal void ClosePageInfo()
    {
        if (!_pageInfoOpen) return;
        _pageInfoOpen = false;
        Shell.Post("card-close");
    }

    private void OnShield(object sender, RoutedEventArgs e)
    {
        if (_pageInfoOpen) { ClosePageInfo(); return; }
        if (Environment.TickCount64 - _pageInfoClosedAt < 300) return; // the click that closed it, not a new one
        ShowPageInfo();
    }

    private long _pageInfoClosedAt;

    /// <summary>Something on the card was used (a switch, a button, a choice), or it closed.</summary>
    private void OnShellCard(string id, string action, System.Text.Json.JsonElement m)
    {
        if (id.StartsWith("perm#", StringComparison.Ordinal)) { OnPermissionCard(id, action, m); return; }
        if (id != "page#" + _pageInfoRun) return;
        if (action == "closed") { _pageInfoOpen = false; _pageInfoClosedAt = Environment.TickCount64; return; }
        if (_pageInfoUse.TryGetValue(Str(m, "row"), out var use)) use(m);
    }

    internal void ShowPageInfo() => ShowPageInfo(update: false);

    private void ShowPageInfo(bool update, bool barCame = false)
    {
        // It hangs from the bar (the address field, or an app's shield): a folded bar comes down first (by the interface's
        // own word that it is down, not only the window's wish), then the card.
        if (!update && !barCame && BarFoldedNow && !(_barDown && _barWanted))
        {
            HoldBar(1500);
            var asked = DateTime.UtcNow;
            var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            later.Tick += (_, _) =>
            {
                var waited = (DateTime.UtcNow - asked).TotalMilliseconds;
                if (_pageInfoOpen || !BarFoldedNow) { later.Stop(); return; }
                if (_barDown) { if (waited < 200) return; }      // down: let its slide finish, so the card hangs from where it stops
                else if (waited < 900) return;                  // still coming
                later.Stop();
                if (_barDown) ShowPageInfo(false, barCame: true);
            };
            later.Start();
            return;
        }
        if (Active is not { } tab || tab.IsStartPage || !tab.Url.StartsWith("http", StringComparison.Ordinal)) { ShowShield(); return; }
        var url = tab.Url;
        var host = HostOnly(url).Replace("www.", "");
        var site = FilterEngine.SiteOf(HostOnly(url));
        var secure = url.StartsWith("https://", StringComparison.Ordinal);
        var local = Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host.EndsWith(".local", StringComparison.Ordinal));
        var prefs = SiteSettings.For(_settings, url);
        var origin = OriginOf(url);
        var rows = new List<object>();
        var use = new Dictionary<string, Action<System.Text.Json.JsonElement>>();
        static object Rule() => new { k = "rule" };
        void Row(string id, string label, string note, string? tone, object control, Action<System.Text.Json.JsonElement> act)
        {
            rows.Add(new { k = "row", id, label, note, tone, control });
            use[id] = act;
        }
        void Choice(string id, string label, string now, (string Text, bool Chosen, Action Pick)[] choices)
        {
            rows.Add(new { k = "choice", id, label, value = now, choices = choices.Select(c => new { text = c.Text, chosen = c.Chosen }).ToArray() });
            use[id] = m => { if (Index(m, "value") is { } i && i >= 0 && i < choices.Length) choices[i].Pick(); };
        }

        // The site and its connection (his pick from the prototype, 2026-12-14: counts in three tiles, what the site may use as
        // one grouped list, sleep, and the buttons at the bottom).
        var plain = !secure && !local;
        rows.Add(new
        {
            k = "head", close = true, title = host, icon = SiteIcons.For(url) is { } icon ? IconUrl(icon) : null, glyph = "\uE774",
            lineGlyph = plain ? "\uE7BA" : "\uE72E", warn = plain,
            line = secure ? "Connection is private" : local ? "This computer or your network" : "Not private: what you send here can be read on the way",
        });

        // What the page is using right now (microphone, camera, screen), with Stop.
        if (tab.Capturing != CaptureKind.None)
        {
            Row("capture", SoundRules.Using(tab.Capturing), "Now, on this page", "accent", new { button = "Stop" }, _ => { StopCapture(tab); ClosePageInfo(); });
            rows.Add(Rule());
        }

        // This page's counts, and what the site keeps on this computer (read from the engine, the card follows).
        var allowed = IsAllowedSite(url);
        var on = _settings.BlockAds && !allowed;
        var stored = s_siteStored.TryGetValue(origin, out var bytes) ? Services.Format.Bytes(bytes) : "\u2026";
        rows.Add(new
        {
            k = "stats",
            items = new object[]
            {
                new { n = on ? tab.BlockedAds.ToString("N0") : "Off", label = "ads blocked", tone = on && tab.BlockedAds > 0 ? "accent" : null },
                new { n = on ? tab.BlockedTrackers.ToString("N0") : "Off", label = "trackers blocked", tone = on && tab.BlockedTrackers > 0 ? "accent" : null },
                new { n = stored, label = "stored here", tone = (string?)null },
            },
        });

        // Blocking on this site.
        Row("block", "Protection on this site",
            !_settings.BlockAds ? "Off everywhere (Settings)" : !on ? "Off on this site" : "Ads and trackers are blocked here",
            null, new { @switch = on }, m =>
            {
                var v = Flag(m, "value");
                if (!_settings.BlockAds) { _settings.BlockAds = true; }
                _settings.AdAllowSites.RemoveAll(d => d == site);
                if (!v) _settings.AdAllowSites.Add(site);
                _settings.Commit();
                tab.View?.CoreWebView2?.Reload();
                UpdateShield();
                Refresh();
            });

        // What the site may use, remembered for the site.
        rows.Add(new { k = "hdr", text = "This site may use" });
        var perms = new List<object>();
        void Perm(string id, string glyph, string label, string now, (string Text, bool Chosen, Action Pick)[] choices)
        {
            perms.Add(new { id, glyph, label, value = now, choices = choices.Select(c => new { text = c.Text, chosen = c.Chosen }).ToArray() });
            use[id] = m => { if (Index(m, "value") is { } i && i >= 0 && i < choices.Length) choices[i].Pick(); };
        }
        foreach (var (label, kind, glyph) in new[] { ("Camera", CoreWebView2PermissionKind.Camera, "\uE722"), ("Microphone", CoreWebView2PermissionKind.Microphone, "\uE720"), ("Location", CoreWebView2PermissionKind.Geolocation, "\uE707"), ("Notifications", CoreWebView2PermissionKind.Notifications, "\uEA8F") })
        {
            var now = PermissionOf(prefs, kind);
            if (now == SitePermission.Ask && EngineChoice(origin, kind) is { } remembered) now = remembered; // answered at the engine's prompt
            var k = kind;
            Perm("perm-" + label, glyph, label, now switch { SitePermission.Allow => "Allow", SitePermission.Block => "Block", _ => kind == CoreWebView2PermissionKind.Notifications ? "Block" : "Ask" },
                [("Ask", now == SitePermission.Ask, () => SetPermission(k, SitePermission.Ask)), ("Allow", now == SitePermission.Allow, () => SetPermission(k, SitePermission.Allow)), ("Block", now == SitePermission.Block, () => SetPermission(k, SitePermission.Block))]);
        }
        var popupsOn = prefs.Popups == true;
        Perm("popups", "\uE8A7", "Pop-ups", popupsOn || !_settings.BlockPopups ? "Allow" : "Block",
            [("Block (the usual)", !popupsOn, () => SetPrefs(p => p with { Popups = null })), ("Allow on this site", popupsOn, () => SetPrefs(p => p with { Popups = true }))]);
        // Sound: "Mute site", for every tab and app window of the site, remembered.
        Perm("sound", "\uE767", "Sound", prefs.Muted ? "Muted" : tab.IsMuted ? "Tab muted" : "Allow",
            [("Allow", !prefs.Muted, () => { MuteSite(tab, false); Refresh(); }), ("Mute this site", prefs.Muted, () => { MuteSite(tab, true); Refresh(); })]);
        rows.Add(new { k = "perms", items = perms.ToArray() });
        // Reset: what this site was allowed or refused goes back to the usual (as Chrome's "Reset permissions").
        if (prefs.Camera != SitePermission.Ask || prefs.Microphone != SitePermission.Ask || prefs.Location != SitePermission.Ask || prefs.Notifications != SitePermission.Ask || prefs.Popups is not null
            || PermissionKinds.Any(k => EngineChoice(origin, k) is not null))
        {
            Row("reset", "Reset permissions", "Back to asking, as on a first visit", null, new { button = "Reset" }, async _ =>
            {
                foreach (var k in PermissionKinds) await SetEnginePermissionAsync(tab, origin, k, SitePermission.Ask);
                SetPrefs(p => p with { Camera = SitePermission.Ask, Microphone = SitePermission.Ask, Location = SitePermission.Ask, Notifications = SitePermission.Ask, Popups = null });
            });
        }

        // Sleep: "Never sleep these sites", from here.
        var sleepHost = SleepHost(url);
        if (IsSiteName(sleepHost))
        {
            var awake = _settings.KeepAwakeSites.Contains(sleepHost);
            Row("sleep", "Let this tab sleep", awake ? "Kept awake: it never sleeps" : "Sleeps when you have not used it for a while", null, new { @switch = !awake },
                m => { KeepAwake(sleepHost, !Flag(m, "value")); Refresh(); });
        }

        // The way to the rest, and clearing what the site keeps.
        rows.Add(new { k = "foot", buttons = new object[] { new { id = "more", text = "All site settings", style = "ghost" }, new { id = "clear", text = "Clear data for this site", style = "secondary danger" } } });
        use["more"] = _ => { ClosePageInfo(); ShowShield(); };
        use["clear"] = async _ =>
        {
            if (!Controls.AskDialog.Ask(DialogOwner, $"Clear data for {host}?", "Its cookies and what it stored on this computer go. You will be signed out of it.", "Clear")) return;
            await ClearSiteDataAsync(tab, url);
            s_siteStored.Remove(origin);
            ShowToast($"Data for {host} cleared", "The page loads again.");
        };

        _pageInfoUse = use;
        if (!update)
        {
            _pageInfoRun++;
            _pageInfoOpen = true;
            // What the engine itself remembered (a camera prompt answered with Allow, say): read afresh, and the card follows.
            _ = ReadEnginePermissionsAsync(tab, origin, () => Refresh());
            _ = ReadSiteStoredAsync(tab, origin, () => Refresh());
        }
        // Under the address field, on its left edge, 6 px below it (the shield's command says where the field is).
        Shell.Post("card", new { id = "page#" + _pageInfoRun, update, label = $"About {host}", anchor = "#omnibox, #app-shield", dx = 0, dy = 6, width = 360, rows = rows.ToArray() });

        void Refresh() { if (_pageInfoOpen && Active == tab) ShowPageInfo(update: true); }
        void SetPrefs(Func<SitePrefs, SitePrefs> change) { SiteSettings.Change(_settings, url, change); _settings.Commit(); Refresh(); }
        async void SetPermission(CoreWebView2PermissionKind kind, SitePermission to)
        {
            await SetEnginePermissionAsync(tab, origin, kind, to); // the engine's own memory follows, so the two never disagree
            SetPrefsFor(kind, to);
        }
        void SetPrefsFor(CoreWebView2PermissionKind kind, SitePermission to) => SetPrefs(p => kind switch
        {
            CoreWebView2PermissionKind.Camera => p with { Camera = to },
            CoreWebView2PermissionKind.Microphone => p with { Microphone = to },
            CoreWebView2PermissionKind.Geolocation => p with { Location = to },
            _ => p with { Notifications = to },
        });
    }

    /// <summary>What each site keeps on this computer (its storage, as the engine counts it), read when its card opens.</summary>
    private static readonly Dictionary<string, long> s_siteStored = [];

    private static async Task ReadSiteStoredAsync(BrowserTab tab, string origin, Action changed)
    {
        if (origin.Length == 0 || tab.View?.CoreWebView2 is not { } core) return;
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Storage.getUsageAndQuota", System.Text.Json.JsonSerializer.Serialize(new { origin }));
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var bytes = doc.RootElement.TryGetProperty("usage", out var u) && u.TryGetDouble(out var d) ? (long)d : 0;
            if (s_siteStored.TryGetValue(origin, out var had) && had == bytes) return;
            s_siteStored[origin] = bytes;
            changed();
        }
        catch { /* a page gone, or an engine without it: the tile keeps its dots */ }
    }

    private static readonly CoreWebView2PermissionKind[] PermissionKinds =
        [CoreWebView2PermissionKind.Camera, CoreWebView2PermissionKind.Microphone, CoreWebView2PermissionKind.Geolocation, CoreWebView2PermissionKind.Notifications];

    /// <summary>What the engine remembered per site (origin, kind): an answer given at its own prompt.</summary>
    private static readonly Dictionary<(string Origin, CoreWebView2PermissionKind Kind), SitePermission> s_enginePermissions = [];

    private static string OriginOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}".ToLowerInvariant() : "";

    private static SitePermission? EngineChoice(string origin, CoreWebView2PermissionKind kind) =>
        s_enginePermissions.TryGetValue((origin, kind), out var p) ? p : null;

    /// <summary>Reads the engine's remembered answers for <paramref name="origin"/>; <paramref name="changed"/> runs if they differ from what was shown.</summary>
    private static async Task ReadEnginePermissionsAsync(BrowserTab tab, string origin, Action changed)
    {
        if (origin.Length == 0 || tab.View?.CoreWebView2 is not { } core) return;
        try
        {
            var all = await core.Profile.GetNonDefaultPermissionSettingsAsync();
            var fresh = new Dictionary<CoreWebView2PermissionKind, SitePermission>();
            foreach (var setting in all)
            {
                if (!string.Equals(setting.PermissionOrigin.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase) || !PermissionKinds.Contains(setting.PermissionKind)) continue;
                if (setting.PermissionState == CoreWebView2PermissionState.Allow) fresh[setting.PermissionKind] = SitePermission.Allow;
                else if (setting.PermissionState == CoreWebView2PermissionState.Deny) fresh[setting.PermissionKind] = SitePermission.Block;
            }
            var differs = false;
            foreach (var k in PermissionKinds)
            {
                var had = EngineChoice(origin, k);
                fresh.TryGetValue(k, out var now);
                var has = fresh.ContainsKey(k) ? now : (SitePermission?)null;
                if (had == has) continue;
                differs = true;
                if (has is { } v) s_enginePermissions[(origin, k)] = v; else s_enginePermissions.Remove((origin, k));
            }
            if (differs) changed();
        }
        catch { /* an older engine without this, or a page gone: the card shows Vireo's own choice */ }
    }

    /// <summary>Sets the engine's own memory for a site (Ask: forget, so it asks again).</summary>
    private static async Task SetEnginePermissionAsync(BrowserTab tab, string origin, CoreWebView2PermissionKind kind, SitePermission to)
    {
        if (to == SitePermission.Ask) s_enginePermissions.Remove((origin, kind)); else s_enginePermissions[(origin, kind)] = to;
        if (origin.Length == 0 || tab.View?.CoreWebView2 is not { } core) return;
        var state = to switch { SitePermission.Allow => CoreWebView2PermissionState.Allow, SitePermission.Block => CoreWebView2PermissionState.Deny, _ => CoreWebView2PermissionState.Default };
        try { await core.Profile.SetPermissionStateAsync(kind, origin, state); }
        catch { /* an older engine: Vireo's own choice still decides at the next request */ }
    }

    private static SitePermission PermissionOf(SitePrefs p, CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => p.Camera,
        CoreWebView2PermissionKind.Microphone => p.Microphone,
        CoreWebView2PermissionKind.Geolocation => p.Location,
        CoreWebView2PermissionKind.Notifications => p.Notifications,
        _ => SitePermission.Ask,
    };

    /// <summary>A site's cookies and stored data (through the engine's own clearing for that origin), then the page again.</summary>
    private static async Task ClearSiteDataAsync(BrowserTab tab, string url)
    {
        if (tab.View?.CoreWebView2 is not { } core || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
        try
        {
            foreach (var c in await core.CookieManager.GetCookiesAsync(url)) core.CookieManager.DeleteCookie(c);
            var origin = $"{u.Scheme}://{u.Authority}";
            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", System.Text.Json.JsonSerializer.Serialize(new { origin, storageTypes = "all" }));
        }
        catch { /* a page that went away */ }
        core.Reload();
    }

    /// <summary>What a site asks to use: its remembered choice, else (notifications) no, else the engine asks.</summary>
    private void DecidePermission(BrowserTab tab, CoreWebView2 core, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (PermissionCardForTest) PermissionRequestsForTest.Add($"{e.PermissionKind} user:{e.IsUserInitiated}");
        var choice = PermissionOf(SiteSettings.For(_settings, e.Uri.Length > 0 ? e.Uri : core.Source), e.PermissionKind);
        // A call (camera or microphone not refused): "Save memory in mini mode" never puts this tab to sleep.
        if (choice != SitePermission.Block && e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone) tab.InCall = true;
        if (choice == SitePermission.Allow) { e.State = CoreWebView2PermissionState.Allow; return; }
        if (choice == SitePermission.Block || e.PermissionKind == CoreWebView2PermissionKind.Notifications)
        {
            e.State = CoreWebView2PermissionState.Deny;
            if (e.PermissionKind == CoreWebView2PermissionKind.Notifications) tab.NotificationsRefused++;
            return;
        }
        // Not decided yet: Vireo asks in its own card (MainWindow.PermissionPrompt.cs), not the engine's box.
        AskPermission(tab, e);
    }

    /// <summary>Pop-ups a person allowed for a site open there (the rest follow the setting).</summary>
    private bool BlockPopupsOn(string pageUrl) => _settings.BlockPopups && SiteSettings.For(_settings, pageUrl).Popups != true;
}
