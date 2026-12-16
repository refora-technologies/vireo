using Microsoft.Web.WebView2.Core;
using Vireo.Controls;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Shred, in All tabs (as on the phone's tab screen): all tabs (every tab closes, every site's cookies, storage and cache
/// go, and one new tab is left) or only the site of the tab you are on. History, bookmarks and downloads stay. The cards go
/// with the animation picked in Settings (Splash unless changed), then the cards left close up the gaps. Not in private
/// windows: nothing is kept there anyway.
/// </summary>
public partial class MainWindow
{
    private TaskCompletionSource<(int Frames, double Worst)>? _shredDone;
    private bool _shredding;

    /// <summary>Self-tests: how many frames the last shred drew, its longest wait between two frames, and its speed.</summary>
    internal int ShredFrames { get; private set; }
    internal double ShredWorstGapMs { get; private set; }
    internal double ShredSpeed { get; set; } = 1;
    internal Task? ShredFinished { get; private set; }

    // Self-test hooks for the real-key step.
    internal bool FindShowing => _findOpen;
    internal bool AddressFocused => Address.IsKeyboardFocused;
    internal void FocusAddressForTest() => Address.Focus();
    internal void CloseDrawerForTest() => CloseDrawer();
    internal void CloseFindForTest() => CloseFind();

    private static bool SameSite(BrowserTab t, string site)
    {
        var host = HostOf(t.Url);
        return host.Length > 0 && (host.Equals(site, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase) || site.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));
    }

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.Host : "";

    private string? ShredSite()
    {
        var host = Active is { } a ? HostOf(a.Url) : "";
        if (host.Length == 0 || host == StartHost) host = _tabs.Select(t => HostOf(t.Url)).FirstOrDefault(h => h.Length > 0 && h != StartHost) ?? "";
        if (host.Length == 0) return null;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    private void AskShred()
    {
        if (_shredding || _private) return;
        var site = ShredSite();
        var sites = _tabs.Select(t => HostOf(t.Url)).Where(h => h.Length > 0 && h != StartHost).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var answer = ShredDialog.Ask(DialogOwner, _tabs.Count, sites, site, site is null ? 0 : _tabs.Count(t => SameSite(t, site)), _settings, () => _settings.Commit());
        if (answer is { } all) _ = ShredAsync(all, all ? null : site);
    }

    /// <summary>
    /// Shreds: the cards first (what you see), then the data and the tabs, then the grid closes up while the last bits
    /// finish. <paramref name="motion"/> overrides the setting (self-tests).
    /// </summary>
    internal async Task ShredAsync(bool all, string? site, string? motion = null)
    {
        if (_shredding || _private || !OverviewShowing) return;
        var doomed = _tabs.Where(t => all || site is not null && SameSite(t, site)).ToList();
        if (doomed.Count == 0) return;
        _shredding = true;
        var finished = new TaskCompletionSource();
        ShredFinished = finished.Task;
        try
        {
            // The cards go first (what you see, drawn by the interface: Shell/shred.js), then the data and the tabs.
            _shredDone = new TaskCompletionSource<(int, double)>();
            var red = ShredPlay.Red;
            Shell.Post("shred", new
            {
                ids = doomed.Select(TabId).ToArray(),
                kind = motion ?? _settings.ShredMotion,
                speed = ShredSpeed,
                light = App.LightLook,
                red = Css(red),
                bg = Css(((System.Windows.Media.SolidColorBrush)UiKit.Brush("Bg")).Color),
            });
            var (frames, worst) = await Within(_shredDone.Task, 60000);
            ShredFrames = frames;
            ShredWorstGapMs = worst;
            finished.TrySetResult();

            // The tabs close and the grid closes up once the last bits have gone: that work never lands mid-animation.
            await ShredDataAsync(all, site, doomed);
            BrowserTab? fresh = null;
            if (all || doomed.Count == _tabs.Count) fresh = await OpenTabAsync(null);
            foreach (var tab in doomed) await CloseTabAsync(tab, remember: false);
            if (fresh is null && Active?.View is { } v) v.IsVisible = false; // still under All tabs
            var removed = doomed.Select(TabId).ToArray();
            foreach (var id in removed) _overviewTabs.Remove(id);
            if (fresh is not null) _overviewTabs[TabId(fresh)] = fresh;
            Shell.Post("overview-closeup", new { removed, fresh = fresh is null ? null : OverviewCardOf(fresh), count = _tabs.Count, tidy = TidyItems() });
            if (fresh is not null) _ = PictureFreshAsync(fresh);
            var n = doomed.Count;
            ShowToast(all ? "Shredded" : $"{site} shredded", all ? $"All {n} {(n == 1 ? "tab" : "tabs")} · a fresh start" : $"{n} {(n == 1 ? "tab" : "tabs")} closed");
        }
        catch (Exception e) { App.Log("shredding", e); finished.TrySetResult(); }
        finally { _shredding = false; }
    }

    /// <summary>
    /// The fresh tab's card shows its real start page, not the empty "New tab" mark: its page loads under All tabs (which
    /// covers it), is pictured once drawn, then steps aside as the page under All tabs always does.
    /// </summary>
    private async Task PictureFreshAsync(BrowserTab tab)
    {
        try
        {
            for (var i = 0; i < 40 && (tab.IsLoading || tab.View?.CoreWebView2 is null); i++) await Task.Delay(100);
            if (!OverviewShowing || Active != tab || tab.View is not { } view) return;
            view.IsVisible = true; // under All tabs, which covers it
            await Task.Delay(350); // its first frames drawn
            if (OverviewShowing && _tabs.Contains(tab) && await CapturePageAsync(tab, forCard: true) is not null && tab.Picture is { } picture)
                Shell.Post("overview-picture", new { id = TabId(tab), picture });
        }
        catch (Exception e) { App.Log("fresh tab picture", e); }
        finally { if (OverviewShowing && Active == tab && tab.View is { } v) v.IsVisible = false; }
    }

    /// <summary>
    /// What the sites kept: all of it (cookies, storage, cache), or one site's (its cookies and stored data, for http and
    /// https, with and without www.).
    /// </summary>
    private async Task ShredDataAsync(bool all, string? site, List<BrowserTab> doomed)
    {
        var core = _tabs.Select(t => t.View?.CoreWebView2).FirstOrDefault(c => c is not null);
        if (core is null) return;
        try
        {
            if (all) { await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllSite | CoreWebView2BrowsingDataKinds.DiskCache); return; }
            if (site is null) return;
            foreach (var c in await core.CookieManager.GetCookiesAsync(""))
            {
                var domain = c.Domain.TrimStart('.');
                if (domain.Equals(site, StringComparison.OrdinalIgnoreCase) || domain.EndsWith("." + site, StringComparison.OrdinalIgnoreCase)) core.CookieManager.DeleteCookie(c);
            }
            var hosts = doomed.Select(t => HostOf(t.Url)).Append(site).Append(Uri.CheckHostName(site) == UriHostNameType.Dns ? "www." + site : "").Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var host in hosts)
                foreach (var scheme in new[] { "https", "http" })
                    await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", System.Text.Json.JsonSerializer.Serialize(new { origin = $"{scheme}://{host}", storageTypes = "all" }));
        }
        catch (Exception e) { App.Log("shredding site data", e); }
    }
}
