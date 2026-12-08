using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Browser intelligence: what Vireo learns from real use, on this computer only, and never in private windows.
//  - the address bar: frecency ranking (Library.Search), finishing a site's name as you type, "Switch to tab", apps as
//    "Open in app window", quick sums;
//  - a site you visit often that has an app in the widget's catalogue is offered as an app, once;
//  - "Order by use" for the widget's apps and the start page's sites;
//  - housekeeping in All tabs: the same page open twice, tabs untouched for days (only ever suggested).
public partial class MainWindow
{
    /// <summary>Launch counts and the sites already offered as apps (learned.json in the profile folder).</summary>
    internal static UseMemory Learned => Controls.PrismWidget.Shown.Learned;

    private static Dictionary<string, (int Visits, double Score)>? s_siteUse;
    private static DateTime s_siteUseAt;

    /// <summary>Each site's use from history (all its pages), worked out at most once a minute (history can hold 20,000 pages).</summary>
    internal static Dictionary<string, (int Visits, double Score)> SiteUse()
    {
        if (s_siteUse is null || DateTime.UtcNow - s_siteUseAt > TimeSpan.FromMinutes(1))
        {
            s_siteUse = Controls.PrismWidget.Shown.Library?.SiteUse(DateTime.Now) ?? [];
            s_siteUseAt = DateTime.UtcNow;
        }
        return s_siteUse;
    }

    private static void ForgetSiteUse() => s_siteUse = null;

    // ---- "Order by use" ----

    /// <summary>"Order by use" (off by default): the widget's apps and the start page's sites by real use. One setting for Settings and the widget.</summary>
    internal static bool OrderByUse
    {
        get => Controls.PrismWidget.Shown.Settings.OrderByUse;
        set
        {
            var s = Controls.PrismWidget.Shown.Settings;
            if (s.OrderByUse == value) return;
            s.OrderByUse = value;
            s.Commit();
        }
    }

    /// <summary>
    /// How much each of the widget's apps is used: launches (from the widget, the address bar, Start menu shortcuts) plus
    /// visits to its site in the browser. Only apps with real use are listed.
    /// </summary>
    internal static Dictionary<string, double> AppUse(IEnumerable<WebApp> apps)
    {
        var now = DateTime.UtcNow;
        var sites = SiteUse();
        var scores = new Dictionary<string, double>();
        foreach (var a in apps)
        {
            var score = Learned.Score("app:" + a.Id, now) * 2 + (Frecency.SiteOf(a.Url) is { } site && sites.TryGetValue(site, out var u) ? u.Score : 0);
            if (score > 0) scores[a.Id] = Math.Round(score, 2);
        }
        return scores;
    }

    /// <summary>The start page's sites in order of use when "Order by use" is on (a stable sort: unused ones keep their places).</summary>
    private List<PinnedSite> SitesInOrder()
    {
        var sites = _settings.PinnedSites.Take(10).ToList();
        if (!_settings.OrderByUse || _private) return sites;
        var use = SiteUse();
        return [.. sites.Select((p, i) => (p, i, score: Frecency.SiteOf(p.Url) is { } s && use.TryGetValue(s, out var u) ? u.Score : 0))
            .OrderByDescending(x => x.score).ThenBy(x => x.i).Select(x => x.p)];
    }

    /// <summary>An app was opened: one more use for "Order by use". (App windows are never private.)</summary>
    internal static void NoteAppUse(string id)
    {
        if (!string.IsNullOrEmpty(id)) Learned.Note("app:" + id);
    }

    // ---- Clear what Vireo learned ----

    /// <summary>Forgets what Vireo learned: app use, the sites offered as apps, and the places remembered in pages. History is separate.</summary>
    internal void ClearLearned()
    {
        foreach (var p in Core.ProfileContext.Loaded) p.Learned.Clear();
        foreach (var p in Core.ProfileContext.Loaded) if (p.HasPlaces) p.Places.Clear();
        ForgetSiteUse();
        ForgetHabits();
        foreach (var w in s_windows) w._homeTopKey = w._homeContinueKey = "";
    }

    // ---- The address bar ----

    /// <summary>What was really typed while a finished site name is showing ("yout" while "youtube.com" is in the box).</summary>
    private string? _inlineTyped;
    /// <summary>The last change was a letter typed at the end (not a deletion, a paste or a word put in by Vireo).</summary>
    private bool _inlineArmed;
    private bool _inlineFilling;

    /// <summary>The text suggestions are for: what was typed, without the part Vireo filled in.</summary>
    private string QueryText()
    {
        var text = Address.Text;
        if (_inlineTyped is { } t && text.Length > t.Length && text.StartsWith(t, StringComparison.Ordinal)
            && Address.SelectionStart == t.Length && Address.SelectionStart + Address.SelectionLength == text.Length)
            return t.Trim();
        return text.Trim();
    }

    /// <summary>Finishes the top site's name after what was typed, selected, so typing on replaces it and Backspace removes it.</summary>
    private void TryInlineComplete(string text, List<Suggestion> mine)
    {
        if (!_inlineArmed || Address.Text != text || Address.SelectionLength > 0 || Address.CaretIndex != text.Length) return;
        if (Omni.InlineCompletion(text, mine.Where(s => !s.IsSearch && s.AppId is null && s.Answer is null).Select(s => s.Url)) is not { } full) return;
        _inlineFilling = true;
        try
        {
            Address.Text = full;
            Address.Select(text.Length, full.Length - text.Length);
            _inlineTyped = text;
        }
        finally { _inlineFilling = false; }
    }

    internal string InlineTyped => _inlineTyped ?? "";
    internal string AddressText => Address.Text;
    internal (int Start, int Length) AddressSelection => (Address.SelectionStart, Address.SelectionLength);

    /// <summary>For the self-test: letters typed at the end of the address bar, as the keyboard would (so the site's name may be finished).</summary>
    internal void TypeLettersInAddress(string text)
    {
        Address.Focus();
        _typed = true;
        _inlineArmed = true;
        Address.Text = text;
        Address.CaretIndex = text.Length;
    }

    /// <summary>For the self-test: Enter in the address bar.</summary>
    internal void PressEnterInAddress()
    {
        OnAddressKey(Key.Enter, ModifierKeys.None);
    }

    internal void PickSuggestionAt(int index) { if (index >= 0 && index < _suggestions.Count) PickSuggestion(_suggestions[index]); }

    /// <summary>A sum's answer, first in the list ("12*4+2" → "= 50"). Picking it copies the answer.</summary>
    private static Suggestion? SumSuggestion(string text) =>
        Omni.TryCalculate(text, out var v) ? new Suggestion("", "= " + Omni.FormatNumber(v), false, Answer: Omni.FormatNumber(v).Replace(",", "")) : null;

    /// <summary>
    /// An app whose name starts with what was typed: installed apps, then the widget's catalogue, the most used first. It
    /// opens in its own window. Not in private windows (apps share the normal profile) nor in app windows.
    /// </summary>
    private Suggestion? AppSuggestion(string text)
    {
        if (_private || IsApp || text.Length < 2) return null;
        var installed = Profile.Apps.All().Where(a => a.Installed && AppSense.NameMatches(text, a.Name, installed: true)).ToList();
        var candidates = installed.Count > 0 ? installed
            : Controls.PrismWidget.CatalogApps().Where(a => AppSense.NameMatches(text, a.Name, installed: false)).ToList();
        if (candidates.Count == 0) return null;
        var use = AppUse(candidates);
        var best = candidates.OrderByDescending(a => use.GetValueOrDefault(a.Id)).ThenBy(a => a.Name.Length).First();
        return new Suggestion(best.Url, best.Name, false, AppId: best.Id);
    }

    /// <summary>A tab (in this window first, then the other normal windows) already showing the page. A private window looks only at its own tabs.</summary>
    private (MainWindow Window, BrowserTab Tab)? FindOpenTab(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        var key = TabSense.PageKey(url);
        if (key is null) return null;
        var windows = _private ? [this] : new[] { this }.Concat(s_windows.Where(w => w != this && !w._private && !w.IsApp));
        foreach (var w in windows)
            foreach (var t in w._tabs)
                if (!(w == this && t == Active) && TabSense.PageKey(t.Url) == key) return (w, t);
        return null;
    }

    /// <summary>Marks the pages that are open in a tab already: picking one goes to that tab.</summary>
    private List<Suggestion> MarkOpenTabs(List<Suggestion> list) =>
        [.. list.Select(s => !s.IsSearch && s.AppId is null && s.Answer is null && FindOpenTab(s.Url) is not null ? s with { OpenTab = true } : s)];

    /// <summary>What picking a suggestion does: a sum copies its answer, an app opens in its window, an open page's tab comes forward, the rest opens here.</summary>
    private void PickSuggestion(Suggestion s)
    {
        CloseSuggestions();
        if (s.Answer is { } answer)
        {
            try { Clipboard.SetText(answer); } catch { /* the clipboard is busy */ }
            LeaveAddress();
            ShowToast("Copied", answer);
            return;
        }
        if (s.AppId is { } id && ResolveApp(id, Profile.Id) is { } app)
        {
            LeaveAddress();
            _ = OpenAppAsync(app);
            return;
        }
        if (s.OpenTab && FindOpenTab(s.Url) is { } open)
        {
            LeaveAddress();
            if (open.Window != this) open.Window.BringForward();
            _ = open.Window.ActivateAsync(open.Tab);
            return;
        }
        OpenInActive(s.Url);
        FocusPage(Active?.View);
    }

    /// <summary>Back to the page, with its own address in the box.</summary>
    private void LeaveAddress()
    {
        FocusPage(Active?.View);
        if (Active is { } tab) Address.Text = UrlInput.Display(tab.Url);
        RefreshToolbar();
    }

    // ---- Site → app ----

    /// <summary>
    /// A site visited often that has an app in the widget's catalogue (YouTube, Gmail, ...) is offered as an app, quietly
    /// and once: never again for that site, whatever the answer. Not in private or app windows, nor when installed.
    /// </summary>
    private void MaybeOfferApp(BrowserTab tab, string url)
    {
        if (_private || IsApp || tab != Active || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
        if (Controls.PrismWidget.CatalogAppForHost(u.Host) is not { } app) return;
        var site = Frecency.Site(u.Host);
        if (Profile.Learned.WasOffered(site)) return;
        var installed = Profile.Apps.Find(app.Id) is { Installed: true };
        var visits = SiteUse().GetValueOrDefault(site).Visits;
        if (!AppSense.ShouldOffer(visits, alreadyOffered: false, installed, AppWindowFor(app.Id, Profile.Id) is not null)) return;
        Profile.Learned.MarkOffered(site);
        ShowToast($"Open {app.Name} as an app?", "In its own window", null, actions:
        [
            ("Open as app", () => { if (_tabs.Contains(tab)) _ = OpenTabAsAppAsync(tab); }),
            ("No thanks", () => { }),
        ]);
    }

    /// <summary>For the self-test: would visiting this page now offer its app? (It is then offered, and remembered as offered.)</summary>
    internal bool OfferAppForTest(string url)
    {
        ForgetSiteUse();
        if (Active is not { } tab || Frecency.SiteOf(url) is not { } site) return false;
        var was = Profile.Learned.WasOffered(site);
        MaybeOfferApp(tab, url);
        return !was && Profile.Learned.WasOffered(site);
    }

    // ---- Tab housekeeping (All tabs) ----

    /// <summary>The tabs repeating a page already open in this window.</summary>
    internal List<BrowserTab> DuplicateTabs() =>
        TabSense.Duplicates([.. _tabs.Where(t => !t.IsStartPage && !IsSettingsUrl(t.Url))], t => t.Url, t => t == Active, t => t.IsPinned);

    /// <summary>The tabs untouched for days (not the one on screen, pinned ones, or one playing sound).</summary>
    internal List<BrowserTab> StaleTabs()
    {
        var now = DateTime.UtcNow;
        return [.. _tabs.Where(t => !t.IsStartPage && TabSense.IsStale(t.LastShown, now, t == Active, t.IsPinned, t.IsPlayingAudio))];
    }

    internal async Task CloseTabsAsync(List<BrowserTab> tabs)
    {
        foreach (var t in tabs.Where(_tabs.Contains).ToList())
        {
            if (_tabs.Count == 1) break; // the window keeps a tab
            await CloseTabAsync(t);
        }
    }

    /// <summary>
    /// A calm row over the cards in All tabs, only when there is something to tidy: "2 tabs repeat a page — Close
    /// duplicates" and "3 tabs untouched for 3 days — Close them". Nothing is ever closed without a click.
    /// </summary>
    private object[] TidyItems()
    {
        _tidy.Clear();
        var dupes = DuplicateTabs();
        var stale = StaleTabs().Except(dupes).ToList();
        var items = new List<object>();
        void Item(string id, string text, string action, List<BrowserTab> tabs)
        {
            _tidy[id] = tabs;
            items.Add(new { id, text, action, tip = string.Join(" · ", tabs.Take(8).Select(t => t.DisplayTitle)) + (tabs.Count > 8 ? $" · +{tabs.Count - 8} more" : "") });
        }
        if (dupes.Count > 0) Item("dupes", dupes.Count == 1 ? "1 tab repeats a page that is open" : $"{dupes.Count} tabs repeat pages that are open", "Close duplicates", dupes);
        if (stale.Count > 0) Item("stale", stale.Count == 1 ? $"1 tab untouched for {TabSense.StaleAfter.TotalDays:0} days" : $"{stale.Count} tabs untouched for {TabSense.StaleAfter.TotalDays:0} days", stale.Count == 1 ? "Close it" : "Close them", stale);
        return [.. items];
    }
}
