using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Vireo.Services;

namespace Vireo;

// Where the tabs live (top, bottom, left, right) and the drawer that docks beside the page.
public partial class MainWindow
{
    private Settings _settings = new();
    private bool _drawerOpen;

    public Settings Settings => _settings;

    /// <summary>The frame round the floating page (Mica), and the card's corners, in WPF units.</summary>

    private bool Compact =>_settings.VerticalCollapsed && _settings.TabSide is TabSide.Left or TabSide.Right;

    private static void Detach(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    public void SetTabSide(TabSide side)
    {
        if (_settings.TabSide == side) return;
        _settings.TabSide = side;
        _settings.Commit();
        ApplyTabSide(side, animate: true);
    }

    private void ApplyTabSide(TabSide side, bool animate)
    {
        ApplyTabSideCore(side, animate);
        CaptureBarHeights(); // the rows' full heights, for folding the top bar away
    }

    private void ApplyTabSideCore(TabSide side, bool animate)
    {
        var vertical = side is TabSide.Left or TabSide.Right;
        var merged = side != TabSide.Top; // the toolbar moves up into the title row
        Detach(Tabs);
        Detach(Toolbar);
        Detach(SideTabs);
        TopHost.Child = ToolbarHost.Child = LeftHost.Child = RightHost.Child = BottomHost.Child = null;
        SideScroll.Content = null;

        Tabs.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        Tabs.Visibility = Toolbar.Visibility = SideTabs.Visibility = Visibility.Visible;
        TopRow.Height = new GridLength(merged ? 48 : 40);
        ToolbarRow.Height = new GridLength(merged ? 0 : 48);
        BottomRow.Height = new GridLength(side == TabSide.Bottom ? 40 : 0);
        // A private window's frame glows violet instead of green, so it is never mistaken for a normal one.
        if (_private) Background = (Brush)FindResource("PrivateFrameBrush");
        // No mark at the browser's top left: the tabs and the toolbar start at the edge, as in other browsers (an app window
        // shows its own app's icon there, see MainWindow.Apps.cs).
        Brand.Visibility = IsApp ? Visibility.Visible : Visibility.Collapsed;
        TabRowMark.Visibility = Visibility.Collapsed;
        // The page fills the window edge to edge, into its corners (Windows rounds the window's own corners, and the page with
        // them). With Mica the toolbar and tabs sit on the see-through frame above it.
        Body.Margin = new Thickness(0);
        // Somewhere to grab the window, however many tabs (an app's title is that); the first tab starts a little in from the edge.
        TopHost.Margin = new Thickness(side == TabSide.Top ? 8 : 0, 0, 56, 0);
        // With tabs on top the shown tab and the toolbar are one layer, as in File Explorer (on Mica: a lighter layer over
        // the see-through frame); with tabs elsewhere, Mica's toolbar sits on the frame itself.
        if (Mica && side != TabSide.Top) Toolbar.Background = Brushes.Transparent;
        else Toolbar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, side == TabSide.Top ? "TabLayer" : "Surface1");
        Toolbar.BorderThickness = new Thickness(0, 0, 0, Mica && side != TabSide.Top ? 0 : 1);
        PageCard.CornerRadius = new CornerRadius(0);
        PageCard.BorderThickness = new Thickness(0);
        Pages.Margin = new Thickness(0);
        PageShadow.Opacity = 0;
        // The side panel (downloads, history...) sits flush beside the page, with a hairline between them.
        DrawerCard.Margin = new Thickness(0);
        DrawerCard.CornerRadius = new CornerRadius(0);
        DrawerCard.BorderThickness = new Thickness(1, 0, 0, 0);
        Dispatcher.BeginInvoke(UpdateBookmarksBar);

        if (IsApp) { LayOutApp(); return; }
        switch (side)
        {
            case TabSide.Top:
                Tabs.Margin = new Thickness(0);
                TopHost.Child = Tabs;
                ToolbarHost.Child = Toolbar;
                break;
            case TabSide.Bottom:
                Tabs.Margin = new Thickness(8, 0, 8, 0);
                TopHost.Child = Toolbar;
                BottomHost.Child = Tabs;
                BottomHost.Background = Brushes.Transparent;
                break;
            default:
                Tabs.Margin = new Thickness(0);
                TopHost.Child = Toolbar;
                SideScroll.Content = Tabs;
                SideTabs.BorderThickness = new Thickness(0);
                SideTabs.Margin = side == TabSide.Left ? new Thickness(0, 0, 8, 0) : new Thickness(8, 0, 0, 0);
                (side == TabSide.Left ? LeftHost : RightHost).Child = SideTabs;
                break;
        }

        StyleNewTabButton();
        foreach (var h in _headers.Values) { h.Floating = Mica; h.ApplyLayout(side, Compact); }
        SideTabs.BeginAnimation(WidthProperty, null);
        SideTabs.Width = Compact ? 56 : 248;
        SideTitle.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        CollapseButton.HorizontalAlignment = Compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;

        if (!animate) return;
        foreach (var moved in new UIElement[] { Tabs, Toolbar })
        {
            moved.Opacity = 0;
            moved.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        if (vertical)
        {
            var from = side == TabSide.Left ? -24.0 : 24.0;
            var slide = new TranslateTransform(from, 0);
            SideTabs.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    /// <summary>The new-tab button is a round "+" in a row of tabs, and a wide "+ New tab" row in a side list.</summary>
    private void StyleNewTabButton()
    {
        var vertical = _settings.TabSide is TabSide.Left or TabSide.Right;
        if (!vertical)
        {
            _newTabButton.Content = Glyph.Add;
            _newTabButton.Width = _newTabButton.Height = 30;
            // On the tabs' own centre line: a tab in the top row is 34 px tall under a 6 px gap (and the other way round at
            // the bottom), so "+" takes the same gap rather than centring in the whole row.
            _newTabButton.Margin = _settings.TabSide == TabSide.Bottom ? new Thickness(4, 0, 0, 6) : new Thickness(4, 6, 0, 0);
            _newTabButton.VerticalAlignment = VerticalAlignment.Center;
            _newTabButton.HorizontalAlignment = HorizontalAlignment.Left;
            return;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(new TextBlock { Text = Glyph.Add, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Text2") });
        if (!Compact) row.Children.Add(new TextBlock { Text = "New tab", FontFamily = (FontFamily)FindResource("UiFont"), FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Text2") });
        _newTabButton.Content = row;
        _newTabButton.Width = double.NaN;
        _newTabButton.Height = 34;
        _newTabButton.Margin = new Thickness(6, 4, 6, 6);
        _newTabButton.VerticalAlignment = VerticalAlignment.Top;
        _newTabButton.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    private void OnCollapseTabs(object sender, RoutedEventArgs e)
    {
        var collapsing = !_settings.VerticalCollapsed;
        _settings.VerticalCollapsed = collapsing;
        _settings.Commit();
        // The list takes its new width at once (the page beside it resizes once, not on every frame), and its contents fade and
        // slide into their new shape: a move the graphics card makes from a picture, cheap on any laptop.
        SideTabs.BeginAnimation(WidthProperty, null);
        SideTabs.Width = collapsing ? 56 : 248;
        FinishCompact();
        var slide = SideTabs.RenderTransform as TranslateTransform ?? new TranslateTransform();
        SideTabs.RenderTransform = slide;
        var away = _settings.TabSide == TabSide.Left ? -1 : 1;
        Motion.Run(SideTabs, slide, fromX: away * (collapsing ? 6 : 14), toX: 0, fromOpacity: 0.35, toOpacity: 1, Motion.Ms(240), new CubicEase { EasingMode = EasingMode.EaseOut });
    }

    private void FinishCompact()
    {
        foreach (var h in _headers.Values) h.ApplyLayout(_settings.TabSide, Compact);
        SideTitle.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        CollapseButton.HorizontalAlignment = Compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        StyleNewTabButton();
    }

    // ---- Drawer: one panel at a time, docked beside the page ----

    internal double TargetDrawerWidth => ActualWidth > 0 ? Math.Min(400, Math.Max(240, ActualWidth - 280)) : 400;

    internal void OpenDrawer(string title, UIElement body)
    {
        DrawerTitle.Text = title;
        DrawerBody.Content = body;
        MenuPopup.IsOpen = false;
        if (_toast is { IsOpen: true }) _toast.IsOpen = false; // it would hang over the panel; the panel says the same
        FlowDrawerList(body);
        if (_drawerOpen) return;
        _drawerOpen = true;
        // Its room is made once (the page beside it resizes once), then the card slides a little and fades in.
        Drawer.Width = TargetDrawerWidth;
        Motion.Run(DrawerCard, DrawerSlide, fromX: 48, toX: 0, fromOpacity: 0, toOpacity: 1, Motion.Ms(280), new CubicEase { EasingMode = EasingMode.EaseOut });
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
            if (DrawerBody.Content != body) return;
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
        Motion.Run(DrawerCard, DrawerSlide, fromX: 0, toX: 48, fromOpacity: 1, toOpacity: 0, Motion.Ms(200), new CubicEase { EasingMode = EasingMode.EaseIn }, done: () =>
        {
            if (_drawerOpen) return; // opened again meanwhile
            Drawer.Width = 0; // the page takes the room back once, at the end
            DrawerBody.Content = null;
        });
        FocusPage(Active?.View);
    }

    /// <summary>What the side panel shows (for tests); nothing while it is closed.</summary>
    internal object? DrawerContent => _drawerOpen ? DrawerBody.Content : null;

    internal bool IsDrawerShowing(string title) => _drawerOpen && DrawerTitle.Text == title;

    private void ToggleDrawer(string title, Action show)
    {
        if (IsDrawerShowing(title)) CloseDrawer();
        else show();
    }

    private void OnDrawerClose(object sender, RoutedEventArgs e) => CloseDrawer();
    private void OnPrism(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; Controls.PrismWidget.Toggle(); }
    private void OnDownloads(object sender, RoutedEventArgs e) => ToggleDrawer("Downloads", ShowDownloads);
    private void OnMenuDownloads(object sender, RoutedEventArgs e) => ShowDownloads();
    private void OnMenuBookmarks(object sender, RoutedEventArgs e) => ShowBookmarks();
    private void OnMenuExtensions(object sender, RoutedEventArgs e) => ShowExtensions();
    private void OnMenuImport(object sender, RoutedEventArgs e) => ShowImport();
    internal void ShowImport() => OpenDrawer("Import", new Controls.ImportPanel(this));
    private void OnMenuHistory(object sender, RoutedEventArgs e) => ShowHistory();
    private void OnMenuSettings(object sender, RoutedEventArgs e) => ShowSettings();
    private void OnMenuPrivate(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; OpenPrivateWindow(); }
    private void OnBookmark(object sender, RoutedEventArgs e) => BookmarkActive();

    // ---- For the self-test ----

    internal string TabsPlacement =>
        Tabs.Parent == TopHost ? "top" : Tabs.Parent == BottomHost ? "bottom" : SideTabs.Parent == LeftHost ? "left" : SideTabs.Parent == RightHost ? "right" : "nowhere";

    internal Size PagesSize => new(Pages.ActualWidth, Pages.ActualHeight);
    internal double SideWidth => SideTabs.ActualWidth;
    internal double DrawerWidth => Drawer.ActualWidth;
    internal string DataFolder => _dataFolder;
    /// <summary>What Windows makes of the empty tab strip, a tab and "+" (2 = drags the window, 1 = takes the click), and how far "+" sits off the tabs' centre line.</summary>
    internal (int Empty, int Tab, int Plus, double PlusOffCentre) TitleBarForTest()
    {
        var header = Tabs.Children.OfType<Controls.TabHeader>().First();
        Point Mid(FrameworkElement e) => e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2));
        // The strip's empty space: past "+" (the test asks in a window with one tab, so there is plenty).
        var plusEnd = _newTabButton.TranslatePoint(new Point(_newTabButton.ActualWidth, 0), TopHost).X;
        var empty = TopHost.PointToScreen(new Point(Math.Min(plusEnd + 60, TopHost.ActualWidth - 4), TopHost.ActualHeight / 2));
        var off = Mid(_newTabButton).Y - Mid(header).Y;
        return (Native.HitTest(this, empty), Native.HitTest(this, Mid(header)), Native.HitTest(this, Mid(_newTabButton)), off);
    }

    /// <summary>For the self-test: the shown tab's two ends in the tab row, and how much of the row shows beside "+".</summary>
    internal (double Left, double Right, double Shown) ActiveTabInRowForTest()
    {
        if (Active is null || !_headers.TryGetValue(Active, out var h)) return (0, 0, 0);
        var left = h.TranslatePoint(new Point(0, 0), Tabs).X;
        return (left, left + h.ActualWidth, Tabs.Viewport);
    }

    /// <summary>
    /// For the self-test: what Windows makes of the window's top two pixels over a tab and over the close button (12 = the
    /// top edge, which resizes), and just outside its left, right and bottom edges beside the page (10, 11 and 15 resize).
    /// </summary>
    internal (int OverTab, int OverClose, int Left, int Right, int Bottom, string Frame) EdgesForTest()
    {
        var header = Tabs.Children.OfType<Controls.TabHeader>().First();
        var close = CaptionButtons.Children.OfType<FrameworkElement>().Last();
        var top = PointToScreen(new Point(0, 0)).Y + 1;
        Point TopOf(FrameworkElement e) => new(e.PointToScreen(new Point(e.ActualWidth / 2, 0)).X, top);
        var page = Pages.PointToScreen(new Point(0, 0));
        var end = Pages.PointToScreen(new Point(Pages.ActualWidth, Pages.ActualHeight));
        var mid = (page.Y + end.Y) / 2;
        return (Native.HitTest(this, TopOf(header)), Native.HitTest(this, TopOf(close)),
            Native.HitTestUnder(new Point(page.X - 3, mid)), Native.HitTestUnder(new Point(end.X + 2, mid)),
            Native.HitTestUnder(new Point((page.X + end.X) / 2, end.Y + 2)),
            $"frame {Native.FrameExtra(new System.Windows.Interop.WindowInteropHelper(this).Handle)}, page {page.X:0},{page.Y:0}..{end.X:0},{end.Y:0}");
    }

    /// <summary>For tests: buttons in the window and the open menu that a screen reader could not name (their kind and place).</summary>
    internal List<string> NamelessButtonsForTest()
    {
        MenuPopup.IsOpen = true;
        UpdateLayout();
        MenuPopup.Child?.UpdateLayout();
        var missing = Accessibility.Nameless(this).Concat(MenuPopup.Child is { } menu ? Accessibility.Nameless(menu) : [])
            .Select(b => $"{(b.Name.Length > 0 ? b.Name : b.GetType().Name)} '{b.Content}'").ToList();
        MenuPopup.IsOpen = false;
        return missing;
    }

    /// <summary>For tests: where a popup's card sits against an element of the window, in the window's units (left, top, right, bottom gaps).</summary>
    internal (double Left, double Top, double Right, double Bottom) CardAgainst(System.Windows.Controls.Primitives.Popup? popup, FrameworkElement against)
    {
        if (popup is null || UiKit.CardOf<FrameworkElement>(popup) is not { IsVisible: true } card) return (double.NaN, double.NaN, double.NaN, double.NaN);
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var c = card.PointToScreen(new Point(0, 0));
        var c2 = card.PointToScreen(new Point(card.ActualWidth, card.ActualHeight));
        var a = against.PointToScreen(new Point(0, 0));
        var a2 = against.PointToScreen(new Point(against.ActualWidth, against.ActualHeight));
        return ((c.X - a.X) / scale, (c.Y - a.Y) / scale, (a2.X - c2.X) / scale, (a2.Y - c2.Y) / scale);
    }

    internal double OmniBoxHeight => OmniBox.ActualHeight;
    internal (double Left, double Top, double Right, double Bottom) PageCardPlace => CardAgainst(_pageInfo, OmniBox);
    internal (double Left, double Top, double Right, double Bottom) PalettePlace => CardAgainst(_palette, Pages);

    internal int VisibleTabHeaders => Tabs.Children.OfType<Controls.TabHeader>().Count(h => h.ActualWidth > 20 && h.ActualHeight > 20);
    internal void ToggleCollapse() => OnCollapseTabs(this, new RoutedEventArgs());
    internal bool DownloadBadgeShown => DownloadRing.Visibility == Visibility.Visible;
    internal string DownloadBadgeText => DownloadBadge.Text;

    internal async Task RunScriptAsync(Models.BrowserTab tab, string script)
    {
        if (tab.View?.CoreWebView2 is { } core) await core.ExecuteScriptAsync(script);
    }
}
