using System.Windows;
using System.Windows.Controls;
using Vireo.Controls;
using Vireo.Host;
using Vireo.Downloads;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The menu (the Classic layout's): the page's moves as icons, new tab and window, the panels, recently closed tabs, the
/// page's tools (with Translate), and the tabs, how many sleep, with Sleep other tabs.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Closed tabs and windows, newest first, as the menu lists them (Ctrl+Shift+T brings the newest back). One list for all
    /// of a profile's windows (a tab closed in any of them can come back in any), saved with the session; a private window
    /// keeps its own, never saved.
    /// </summary>
    private List<ClosedEntry> _recentlyClosed => _private ? _privateClosed : Profile.Closed;
    private readonly List<ClosedEntry> _privateClosed = [];

    private void RememberClosed(BrowserTab tab)
    {
        _recentlyClosed.RemoveAll(c => c.Window is null && c.Url == tab.Url);
        _recentlyClosed.Insert(0, new ClosedEntry(tab.Url, tab.DisplayTitle, At: DateTime.UtcNow));
        TrimClosed(_recentlyClosed);
    }

    /// <summary>A window closed while others stay open: kept whole (2 or more tabs), or as its one tab.</summary>
    private void RememberClosedWindow()
    {
        if (_private || IsApp || _visitEnded) return;
        var tabs = _tabs.Where(t => !t.IsStartPage && SessionStore.Restorable(t.Url)).ToList();
        if (tabs.Count == 0) return;
        if (tabs.Count == 1) { RememberClosed(tabs[0]); return; }
        var state = CurrentSession();
        var front = state.Tabs[Math.Clamp(state.Active, 0, state.Tabs.Count - 1)];
        _recentlyClosed.Insert(0, new ClosedEntry(front.Url, front.Title, new SessionWindow(state.Tabs, state.Active, state.Place, state.Look, Groups: state.Groups), DateTime.UtcNow));
        TrimClosed(_recentlyClosed);
    }

    private static void TrimClosed(List<ClosedEntry> list)
    {
        while (list.Count(c => c.Window is not null) > SessionStore.MaxClosedWindows) list.RemoveAt(list.FindLastIndex(c => c.Window is not null));
        if (list.Count > SessionStore.MaxClosed) list.RemoveRange(SessionStore.MaxClosed, list.Count - SessionStore.MaxClosed);
    }

    internal IReadOnlyList<ClosedEntry> RecentlyClosed => _recentlyClosed;

    /// <summary>A closed tab opens here; a closed window opens as a window again, where it was, with its tabs asleep.</summary>
    private async Task ReopenAsync(ClosedEntry closed)
    {
        _recentlyClosed.Remove(closed);
        if (closed.Group is { } group && closed.Window is { } gw)
        {
            await ReopenGroupAsync(group, gw);
            return;
        }
        if (closed.Window is { } w)
        {
            OpenWindow(x => x.RestoreSessionAsync(new SessionState(w.Tabs, w.Active, Look: w.Look, Groups: w.Groups)), place: w.Place);
            return;
        }
        await OpenTabAsync(closed.Url);
    }

    /// <summary>How a closed entry reads in a list: a window by its tab count, a tab by its title, a file by its name.</summary>
    internal static string ClosedLabel(ClosedEntry c) =>
        c.Group is { } g && c.Window is { } gw ? $"{g.Name}: {gw.Tabs.Count} tabs" : c.Window is { } w ? $"Window: {w.Tabs.Count} tabs" : ReadableTitle(c.Url, c.Title);

    /// <summary>
    /// A title worth showing: the page's own, or for a file or picture opened straight (no title, or the raw address as one)
    /// its file name, unescaped ("holiday photo.jpg", not "holiday%20photo.jpg?w=1200").
    /// </summary>
    internal static string ReadableTitle(string url, string title)
    {
        var parsed = Uri.TryCreate(url, UriKind.Absolute, out var u);
        // The engine names a page without a title by its address, shown unescaped and without the scheme
        // ("127.0.0.1:8080/files/Quarterly report.pdf"): that is no title either.
        var bare = parsed ? (u!.Authority + Uri.UnescapeDataString(u.AbsolutePath)).TrimEnd('/') : "";
        var bareTitle = title.Trim().TrimEnd('/');
        var isAddress = parsed && (bareTitle.Equals(bare, StringComparison.OrdinalIgnoreCase) || bareTitle.Equals(Uri.UnescapeDataString(url).TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            || bareTitle.Equals(bare.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? bare[4..] : bare, StringComparison.OrdinalIgnoreCase));
        if (title.Length > 0 && !isAddress && !Habits.LooksLikeAddress(title) && !string.Equals(title, url, StringComparison.OrdinalIgnoreCase)) return title;
        if (parsed)
        {
            var name = Uri.UnescapeDataString(u.AbsolutePath.TrimEnd('/'));
            name = name[(name.LastIndexOf('/') + 1)..];
            if (name.Contains('.') && name.Length is > 2 and <= 80) return name;
            return u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
        }
        return title.Length > 0 ? title : url;
    }

    private void CloseMenu() => HideMenu();
    private void OnMenuBack(object sender, RoutedEventArgs e) { CloseMenu(); OnBack(sender, e); }
    private void OnMenuForward(object sender, RoutedEventArgs e) { CloseMenu(); OnForward(sender, e); }
    private void OnMenuReload(object sender, RoutedEventArgs e) { CloseMenu(); OnReload(sender, e); }
    private void OnMenuStar(object sender, RoutedEventArgs e) { CloseMenu(); BookmarkActive(); }

    /// <summary>Share: this page's link, copied (Windows has no share sheet a browser can rely on).</summary>
    private void OnMenuShare(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        if (Active is not { } tab || tab.IsStartPage || string.IsNullOrEmpty(tab.Url)) return;
        try { Clipboard.SetText(tab.Url); ShowToast("Link copied", UrlInput.Display(tab.Url)); }
        catch { ShowToast("Could not copy the link", "Another program is using the clipboard.", isError: true); }
    }

    /// <summary>Recently closed: a short list beside the menu; a click brings that tab back (with its page).</summary>
    private List<MenuEntry> RecentlyClosedEntries()
    {
        var list = new List<MenuEntry>();
        if (_recentlyClosed.Count == 0) list.Add(new MenuEntry("none", "No tabs closed yet", Disabled: true));
        var i = 0;
        foreach (var closed in _recentlyClosed.Take(10))
            list.Add(new MenuEntry($"closed:{i++}", ClosedLabel(closed),
                Hint: closed.Window is { } w ? string.Join(", ", w.Tabs.Select(t => Habits.HostOf(t.Url)).Where(h => h.Length > 0).Distinct().Take(3)) : UrlInput.Display(closed.Url),
                Img: closed.Window is null && FileKind(closed.Url) is not null ? null : IconUrl(SiteIcons.For(closed.Url)),
                Icon: closed.Window is null && FileKind(closed.Url) is not null ? "\uE8A5" : null));
        if (_recentlyClosed.Count > 1)
        {
            list.Add(MenuEntry.Line);
            list.Add(new MenuEntry("closed:all", $"Open all {Math.Min(10, _recentlyClosed.Count)}"));
        }
        if (!_private)
        {
            list.Add(MenuEntry.Line);
            list.Add(new MenuEntry("closed:history", "Show all history", Key: Shortcuts.Label("history")));
        }
        return list;
    }

    /// <summary>
    /// Translate page: through Google Translate, in Windows' language. Asked once (it sends the page's address to Google),
    /// never in a private window, never by itself.
    /// </summary>
    private void OnMenuTranslate(object sender, RoutedEventArgs e)
    {
        CloseMenu();
        if (_private) { ShowToast("Not in private windows", "Translate sends the address to Google."); return; }
        if (Active is not { } tab || tab.IsStartPage || !tab.Url.StartsWith("http", StringComparison.Ordinal)) return;
        if (!_settings.TranslateAsked)
        {
            if (!AskDialog.Ask(DialogOwner, "Translate this page?", "Vireo opens it through Google Translate, so the page's address is sent to Google. Pages are never translated by themselves.", "Translate")) return;
            _settings.TranslateAsked = true;
            _settings.Commit();
        }
        var language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Navigate(tab, $"https://translate.google.com/translate?sl=auto&tl={Uri.EscapeDataString(language)}&u={Uri.EscapeDataString(tab.Url)}");
    }

    /// <summary>
    /// The menu's tabs line (mockup 5): "14 tabs · 3 paused, 1 closed to free memory", and under it "Vireo uses 1.4 GB · Windows
    /// has 5.1 GB free" (read straight from Windows).
    /// </summary>
    private (string Line, string? Under) MemoryLine()
    {
        var paused = _tabs.Count(t => t.Life == TabLife.Suspended);
        var freed = _tabs.Count(t => t.Life == TabLife.Discarded && t.FreedForMemory);
        var asleep = _tabs.Count(t => t.Life == TabLife.Discarded && !t.FreedForMemory); // waiting since Vireo opened: no memory
        var said = SleepSummary(paused, freed);
        if (asleep > 0) said = string.Join(", ", new[] { said, $"{asleep} waiting" }.Where(x => x.Length > 0));
        var line = (_tabs.Count == 1 ? "1 tab" : $"{_tabs.Count} tabs") + (said.Length > 0 ? " · " + said : "");
        var parts = new List<string>();
        try { if (MeasureMemory() is { Bytes: > 0 } used) parts.Add($"Vireo uses {Format.Bytes(used.Bytes)}"); } catch { /* the engine is restarting */ }
        if (WindowsMemory() is { Available: > 0 } w) parts.Add($"Windows has {Format.Bytes(w.Available)} free");
        return (line, parts.Count > 0 ? string.Join(" · ", parts) : null);
    }

    /// <summary>
    /// The menu, as the old one was laid out: the page's moves as a row of icons; Apps, mini mode, new tab and window, open
    /// a file, the top bar; installing the site (an accent card); the panels and recently closed; the page's tools with
    /// zoom; the tabs with Sleep other tabs; Settings and Quit.
    /// </summary>
    internal List<MenuEntry> MainMenuItems()
    {
        var tab = Active;
        var items = new List<MenuEntry>();
        if (UpdateMenuLine is { } update) items.Add(new MenuEntry("update", update, Icon: "\uE777", Kind: "update"));
        var starOn = tab is not null && tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && _library.IsBookmarked(tab.Url);
        items.Add(new MenuEntry(null, Kind: "icons", Sub:
        [
            new MenuEntry("back", Icon: "\uE72B", Hint: Shortcuts.Tip("Back", "back"), Disabled: tab?.CanGoBack != true),
            new MenuEntry("forward", Icon: "\uE72A", Hint: Shortcuts.Tip("Forward", "forward"), Disabled: tab?.CanGoForward != true),
            new MenuEntry("reload", Icon: "\uE72C", Hint: Shortcuts.Tip("Reload", "reload")),
            new MenuEntry("star", Icon: starOn ? Glyph.StarFilled : Glyph.Star, Hint: Shortcuts.Tip(starOn ? "Remove bookmark" : "Bookmark this page", "bookmark"), Accent: starOn),
            new MenuEntry("share", Icon: "\uF00A", Hint: "Copy this page's link"),
        ]));
        items.Add(MenuEntry.Line);
        items.Add(new MenuEntry("apps", "Apps", Key: Shortcuts.Label("apps"), Img: "mark:apps"));
        items.Add(new MenuEntry("mini", "Mini mode", Icon: "\uE8A7", Key: Shortcuts.Label("mini"),
            Hint: "Puts the browser away behind the widget, exactly as it is" + (Shortcuts.Label("mini") is { Length: > 0 } m ? $" ({m} brings it back)" : ""), Kind: "tip-only"));
        if (!IsApp) items.Add(new MenuEntry("newtab", "New tab", Icon: "\uE710", Key: Shortcuts.Label("newtab")));
        items.Add(new MenuEntry("private", "New private window", Icon: "\uF000", Key: Shortcuts.Label("private")));
        items.Add(new MenuEntry("openfile", "Open file…", Icon: "\uE8E5", Key: Shortcuts.Label("openfile")));
        items.Add(new MenuEntry("topbar", TopBarMenuText, Icon: "\uE740"));
        if (OffersInstall) items.Add(new MenuEntry("install-app", "Install as an app", Hint: "Adds this site to Apps", Icon: "", Kind: "install"));
        if (IsApp) items.Add(new MenuEntry("open-in-browser", "Open in Vireo", Icon: "\uE8A7"));
        if (SoundMenuEntry() is { } mute) items.Add(mute);
        if (IsApp && Profile.Apps.Find(_app!.Id) is { Installed: true }) items.Add(new MenuEntry("uninstall", $"Uninstall {_app!.Name}…", Icon: "\uE74D"));
        items.Add(MenuEntry.Line);
        var going = Downloads.Items.Where(i => i.Parent is null && i.State == DownloadState.Downloading).ToList();
        items.Add(going.Count > 0
            ? new MenuEntry("downloads", "Downloads", Icon: "\uE896", Key: $"{going.Count} active · {Format.Speed(going.Sum(i => i.Speed))}".TrimEnd(' ', '·'), Kind: "key-accent")
            : new MenuEntry("downloads", "Downloads", Icon: "\uE896", Key: Shortcuts.Label("downloads"), Kind: "key-quiet"));
        items.Add(new MenuEntry("bookmarks", "Bookmarks", Icon: "\uE728", Key: Shortcuts.Label("bookmarks")));
        items.Add(new MenuEntry("history", "History", Icon: "\uE81C", Key: Shortcuts.Label("history")));
        if (!IsApp) items.Add(new MenuEntry("recent", "Recently closed", Icon: "\uF008", Sub: RecentlyClosedEntries()));
        items.Add(new MenuEntry("extensions", "Extensions", Icon: "\uEA86", Key: Shortcuts.Label("extensions")));
        items.Add(MenuEntry.Line);
        var zoom = tab?.View is { } zoomed ? ZoomOf(zoomed) : 1.0;
        items.Add(new MenuEntry("zoom", "Zoom", Icon: "\uE71E", Kind: "zoom", Value: $"{Math.Round(zoom * 100):0}%", Sub:
        [
            new MenuEntry("zoom-out", Icon: "\uE738", Hint: Shortcuts.Tip("Zoom out", "zoomout")),
            new MenuEntry("zoom-reset", Hint: Shortcuts.Tip("Reset zoom", "zoomreset")),
            new MenuEntry("zoom-in", Icon: "\uE710", Hint: Shortcuts.Tip("Zoom in", "zoomin")),
            new MenuEntry("fullscreen", Icon: "\uE740", Hint: Shortcuts.Tip("Full screen", "fullscreen")),
        ]));
        items.Add(new MenuEntry("find", "Find on page", Icon: "\uE721", Key: Shortcuts.Label("find")));
        items.Add(new MenuEntry("grabber", "Page Grabber", Icon: "\uE8B3", Key: Shortcuts.Label("grabber")));
        items.Add(new MenuEntry("pdf", "Save as PDF", Icon: "\uEA90"));
        items.Add(new MenuEntry("screenshot", "Screenshot", Icon: "\uE722", Key: Shortcuts.Label("screenshot")));
        items.Add(new MenuEntry("translate", "Translate page", Icon: "\uF002", Disabled: _private, Kind: "quiet-disabled"));
        items.Add(MenuEntry.Line);
        if (!IsApp)
        {
            var awake = _tabs.Count(t => t != Active && t.Life == TabLife.Background);
            var (line, under) = MemoryLine();
            items.Add(new MenuEntry("alltabs", line, Icon: "\uF00E", Hint: Shortcuts.Tip("All tabs", "alltabs"), Kind: "tabs", Value: under,
                Button: awake > 0 ? "Sleep other tabs" : null));
        }
        items.Add(new MenuEntry("settings", "Settings", Icon: "\uE713", Key: Shortcuts.Label("settings")));
        items.Add(new MenuEntry("quit", "Quit Vireo", Icon: "\uE7E8", Hint: "Closes the browser and Apps", Kind: "tip-only"));
        return items;
    }

    /// <summary>Opens the menu under its button (the old card's place: its right edge 16 px past the button's).</summary>
    internal void ShowMenu()
    {
        MenuFlowed = Motion.Reduced ? 0 : Math.Min(MainMenuItems().Count, 12);
        // Hung from the menu button where it is now (opened by a key, or after the window was resized, as much as by a click):
        // its left 255 px further left, 3 px below it (where the old menu stood).
        ShowShellMenu("main", -255, 3, MainMenuItems(), OnMainMenu, width: 300, at: "#menu");
        RevealBar(); // the folded top bar stays down while the menu is open
    }


    private void OnMainMenu(string item, bool keep)
    {
        var none = new RoutedEventArgs();
        if (item.StartsWith("closed:", StringComparison.Ordinal))
        {
            var which = item[7..];
            if (which == "all") _ = ReopenAllAsync();
            else if (which == "history") { if (!IsDrawerShowing("History")) ShowHistory(); }
            else if (int.TryParse(which, out var i) && i < _recentlyClosed.Count) _ = ReopenAsync(_recentlyClosed[i]);
            return;
        }
        switch (item)
        {
            case "update": OnMenuUpdate(this, none); break;
            case "back": OnMenuBack(this, none); break;
            case "forward": OnMenuForward(this, none); break;
            case "reload": OnMenuReload(this, none); break;
            case "star": OnMenuStar(this, none); break;
            case "share": OnMenuShare(this, none); break;
            case "apps": OnPrism(this, none); break;
            case "mini": OnMenuMini(this, none); break;
            case "newtab": OnMenuNewTab(this, none); break;
            case "private": OnMenuPrivate(this, none); break;
            case "openfile": OnMenuOpenFile(this, none); break;
            case "topbar": OnMenuToggleTopBar(this, none); break;
            case "install-app": OnMenuInstallApp(this, none); break;
            case "open-in-browser": OnMenuOpenInBrowser(this, none); break;
            case "mute": OnMenuMute(this, none); break;
            case "uninstall": OnMenuUninstallApp(this, none); break;
            case "downloads": OnMenuDownloads(this, none); break;
            case "bookmarks": OnMenuBookmarks(this, none); break;
            case "history": OnMenuHistory(this, none); break;
            case "extensions": OnMenuExtensions(this, none); break;
            case "zoom-out": ZoomActive(1.0 / 1.15); break;
            case "zoom-in": ZoomActive(1.15); break;
            case "zoom-reset": ResetZoomActive(); break;
            case "fullscreen": OnMenuFullscreen(this, none); break;
            case "find": OnMenuFind(this, none); break;
            case "grabber": OnMenuGrabber(this, none); break;
            case "pdf": OnMenuSavePdf(this, none); break;
            case "screenshot": OnMenuScreenshot(this, none); break;
            case "translate": OnMenuTranslate(this, none); break;
            case "alltabs": OnMenuAllTabs(this, none); break;
            case "alltabs:button": _ = SleepOthersFromMenuAsync(); break;
            case "settings": OnMenuSettings(this, none); break;
            case "quit": OnMenuQuit(this, none); break;
        }
    }

    private async Task ReopenAllAsync()
    {
        foreach (var c in _recentlyClosed.Take(10).ToList()) await ReopenAsync(c);
    }

    /// <summary>"Sleep other tabs": the menu stays, and says how many sleep now.</summary>
    private async Task SleepOthersFromMenuAsync()
    {
        await FreeNowAsync();
        if (MenuOpen) ShowMenu();
    }
}
