using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Vireo.Services;

namespace Vireo;

// Where the tabs live (top, bottom, left, right) and the side panel that docks beside the page. The window's interface lays
// them out (Shell/browser.js); this says where, and keeps the side panel's own window over the room the interface leaves.
public partial class MainWindow
{
    private Settings _settings = new();
    private bool _drawerOpen;

    public Settings Settings => _settings;

    private bool Compact => _settings.VerticalCollapsed && _settings.TabSide is TabSide.Left or TabSide.Right;

    public void SetTabSide(TabSide side)
    {
        if (_settings.TabSide == side) return;
        _settings.TabSide = side;
        _settings.Commit();
        ApplyTabSide(side, animate: true);
    }

    private void ApplyTabSide(TabSide side, bool animate)
    {
        QueueWindow();
        Dispatcher.BeginInvoke(UpdateBookmarksBar);
    }

    private void OnCollapseTabs(object sender, RoutedEventArgs e)
    {
        _settings.VerticalCollapsed = !_settings.VerticalCollapsed;
        _settings.Commit();
        QueueWindow();
        PushTips();
    }

    // ---- The side panel: one at a time, docked beside the page ----

    private Controls.DrawerHost? _drawer;

    internal double TargetDrawerWidth => ActualWidth > 0 ? Math.Min(400, Math.Max(240, ActualWidth - 280)) : 400;

    internal void OpenDrawer(string title, UIElement body)
    {
        HideMenu();
        HideToast(); // it would hang over the panel; the panel says the same
        if (_drawer is null)
        {
            _drawer = new Controls.DrawerHost(this);
            _drawer.CloseRequested += CloseDrawer;
            _drawer.Closed += (_, _) => _drawer = null;
        }
        _drawer.Show(title, body);
        FlowDrawerList(body);
        if (_drawerOpen) return;
        _drawerOpen = true;
        // Its room is made once (the page beside it resizes once), then the card slides a little and fades in.
        Shell.Post("drawer", new { open = true, width = TargetDrawerWidth });
        _drawer.SlideIn();
    }

    /// <summary>The interface's room for the side panel moved (opened, the window resized): the panel's window follows it.</summary>
    private void PlaceDrawer()
    {
        if (_drawer is null) return;
        var r = Shell.Layout.Drawer;
        if (r.Width <= 0 || !_drawerOpen) { if (!_drawerOpen) _drawer.Hide(); return; }
        _drawer.Place = r;
        if (!_drawer.IsVisible) _drawer.Show();
    }

    /// <summary>How many rows flowed in when the side panel last opened (for the self-test).</summary>
    internal int DrawerFlowed { get; private set; }

    /// <summary>
    /// Flow: the rows of a panel's list (downloads, history, bookmarks, extensions) follow the card in, 22 ms apart, rising
    /// 7 px. Only the rows that can be seen move (at most 16); the rest are simply there when scrolled to.
    /// </summary>
    private void FlowDrawerList(UIElement body)
    {
        DrawerFlowed = 0;
        if (Motion.Reduced) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_drawer?.Body != body) return;
            var scroll = Descendants<ScrollViewer>(body).FirstOrDefault(s => s.Content is Panel);
            if (scroll?.Content is not Panel list) return;
            var shown = new List<UIElement>();
            foreach (var child in list.Children.OfType<FrameworkElement>())
            {
                if (child.Visibility != Visibility.Visible) continue;
                double top;
                try { top = child.TranslatePoint(new Point(0, 0), scroll).Y; } catch (InvalidOperationException) { continue; }
                if (top > scroll.ActualHeight) break;
                shown.Add(child);
                if (shown.Count == 16) break;
            }
            DrawerFlowed = Motion.Flow(shown, stepMs: 22, capMs: 220, drift: 7, durMs: 300, delayMs: 60);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    internal void CloseDrawer()
    {
        if (!_drawerOpen) return;
        _drawerOpen = false;
        var drawer = _drawer;
        if (drawer is null) { Shell.Post("drawer", new { open = false }); return; }
        drawer.SlideOut(() =>
        {
            if (_drawerOpen) return; // opened again meanwhile
            Shell.Post("drawer", new { open = false }); // the page takes the room back once, at the end
            drawer.Hide();
            drawer.Body = null;
        });
        FocusPage(Active?.View);
    }

    /// <summary>What the side panel shows (for tests); nothing while it is closed.</summary>
    internal object? DrawerContent => _drawerOpen ? _drawer?.Body : null;

    internal bool IsDrawerShowing(string title) => _drawerOpen && _drawer?.Title == title;

    private void ToggleDrawer(string title, Action show)
    {
        if (IsDrawerShowing(title)) CloseDrawer();
        else show();
    }

    private void OnPrism(object sender, RoutedEventArgs e) { HideMenu(); Controls.PrismWidget.Toggle(); }
    private void OnDownloads(object sender, RoutedEventArgs e) => ToggleDrawer("Downloads", ShowDownloads);
    private void OnMenuDownloads(object sender, RoutedEventArgs e) => ShowDownloads();
    private void OnMenuBookmarks(object sender, RoutedEventArgs e) => ShowBookmarks();
    private void OnMenuExtensions(object sender, RoutedEventArgs e) => ShowExtensions();
    private void OnMenuImport(object sender, RoutedEventArgs e) => ShowImport();
    internal void ShowImport() => OpenDrawer("Import", new Controls.ImportPanel(this));
    private void OnMenuHistory(object sender, RoutedEventArgs e) => ShowHistory();
    private void OnMenuSettings(object sender, RoutedEventArgs e) => ShowSettings();
    private void OnMenuPrivate(object sender, RoutedEventArgs e) { HideMenu(); OpenPrivateWindow(); }
    private void OnBookmark(object sender, RoutedEventArgs e) => BookmarkActive();

    // ---- For the self-test ----

    internal string TabsPlacement => _settings.TabSide.ToString().ToLowerInvariant();

    internal Size PagesSize => PageRect.Size;
    internal double DrawerWidth => _drawerOpen ? Shell.Layout.Drawer.Width / Scale : 0;
    internal string DataFolder => _dataFolder;

    /// <summary>
    /// What Windows makes of the empty tab strip, a tab and "+" (2 = drags the window, 1 = takes the click), and how far "+"
    /// sits off the tabs' centre line (from the interface's own layout).
    /// </summary>
    internal (int Empty, int Tab, int Plus, double PlusOffCentre) TitleBarForTest()
    {
        var l = Shell.Layout;
        int At(Host.Win32.RECT r) => r.Width > 0 ? Shell.HitTest(r.Left + r.Width / 2, r.Top + r.Height / 2) : 0;
        var tab = l.Interactive.FirstOrDefault();
        var plus = l.Interactive.Skip(1).FirstOrDefault(r => r.Top == tab.Top || Math.Abs(r.Top - tab.Top) < 20 * l.Scale);
        // The strip's empty space: past "+" (the test asks in a window with one tab, so there is plenty).
        var empty = plus.Width > 0 ? Shell.HitTest(plus.Right + (int)(60 * l.Scale), plus.Top + plus.Height / 2) : 0;
        var off = (plus.Top + plus.Height / 2.0 - (tab.Top + tab.Height / 2.0)) / l.Scale;
        return (empty, At(tab), At(plus), off);
    }

    internal double OmniBoxHeight => 36;
    internal void ToggleCollapse() => OnCollapseTabs(this, new RoutedEventArgs());
    internal bool DownloadBadgeShown => _bar.DownloadsActive;
    internal string DownloadBadgeText => _bar.DownloadsBadge > 0 ? _bar.DownloadsBadge.ToString() : "";

    internal async Task RunScriptAsync(Models.BrowserTab tab, string script)
    {
        if (tab.View?.CoreWebView2 is { } core) await core.ExecuteScriptAsync(script);
    }
}
