using System.Windows;
using System.Windows.Controls;
using Vireo.Controls;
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
    /// <summary>A closed tab, newest first, as the menu lists it (Ctrl+Shift+T brings the newest back).</summary>
    internal sealed record ClosedTab(string Url, string Title);

    private readonly List<ClosedTab> _recentlyClosed = [];

    private void RememberClosed(BrowserTab tab)
    {
        _recentlyClosed.RemoveAll(c => c.Url == tab.Url);
        _recentlyClosed.Insert(0, new ClosedTab(tab.Url, tab.DisplayTitle));
        if (_recentlyClosed.Count > 25) _recentlyClosed.RemoveAt(_recentlyClosed.Count - 1);
    }

    internal IReadOnlyList<ClosedTab> RecentlyClosed => _recentlyClosed;

    private async Task ReopenAsync(ClosedTab closed)
    {
        _recentlyClosed.Remove(closed);
        await OpenTabAsync(closed.Url);
    }

    private void CloseMenu() => MenuPopup.IsOpen = false;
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
    private void OnMenuRecentlyClosed(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MenuRecentButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Left };
        if (_recentlyClosed.Count == 0) menu.Items.Add(new MenuItem { Header = "No tabs closed yet", IsEnabled = false });
        foreach (var closed in _recentlyClosed.Take(10))
        {
            var item = new MenuItem { Header = closed.Title.Length > 0 ? closed.Title : UrlInput.Display(closed.Url), ToolTip = UrlInput.Display(closed.Url) };
            var c = closed;
            item.Click += async (_, _) => { CloseMenu(); await ReopenAsync(c); };
            menu.Items.Add(item);
        }
        if (_recentlyClosed.Count > 1)
        {
            menu.Items.Add(new Separator());
            var all = new MenuItem { Header = $"Open all {Math.Min(10, _recentlyClosed.Count)}" };
            all.Click += async (_, _) => { CloseMenu(); foreach (var c in _recentlyClosed.Take(10).ToList()) await ReopenAsync(c); };
            menu.Items.Add(all);
        }
        menu.IsOpen = true;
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
            if (!AskDialog.Ask(this, "Translate this page?", "Vireo opens it through Google Translate, so the page's address is sent to Google. Pages are never translated by themselves.", "Translate")) return;
            _settings.TranslateAsked = true;
            _settings.Commit();
        }
        var language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Navigate(tab, $"https://translate.google.com/translate?sl=auto&tl={Uri.EscapeDataString(language)}&u={Uri.EscapeDataString(tab.Url)}");
    }

    /// <summary>What the menu says when it opens: the downloads going on, and the tabs (how many sleep).</summary>
    private void FillMenu()
    {
        FillAppMenu();
        FillTopBarMenu();
        var going = Downloads.Items.Where(i => i.Parent is null && i.State == DownloadState.Downloading).ToList();
        MenuDownloadsInfo.Text = going.Count > 0 ? $"{going.Count} active · {Format.Speed(going.Sum(i => i.Speed))}".TrimEnd(' ', '·') : Shortcuts.Label("downloads");
        MenuDownloadsInfo.Foreground = UiKit.Brush(going.Count > 0 ? "Accent" : "Text3");
        var asleep = _tabs.Count(t => t.Life is TabLife.Suspended or TabLife.Discarded);
        var awake = _tabs.Count(t => t != Active && t.Life == TabLife.Background);
        AllTabsText.Text = _tabs.Count == 1 ? "1 tab" : asleep > 0 ? $"{_tabs.Count} tabs · {asleep} asleep" : $"All {_tabs.Count} tabs";
        // The memory the pages really use (every engine process of this profile), read straight from Windows.
        try { if (MeasureMemory() is { Bytes: > 0 } used) AllTabsText.Text += " · " + Format.Bytes(used.Bytes); } catch { /* the engine is restarting */ }
        MenuSleepButton.Visibility = awake > 0 ? Visibility.Visible : Visibility.Collapsed;
        MenuBackButton.IsEnabled = Active?.CanGoBack == true;
        MenuForwardButton.IsEnabled = Active?.CanGoForward == true;
        MenuStarButton.Content = BookmarkButton.Content;
        MenuTranslateButton.IsEnabled = !_private;
        // Never taller than the screen it opens on.
        MenuScroll.MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 120);
    }
}
