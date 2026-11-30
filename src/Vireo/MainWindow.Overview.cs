using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// All tabs (Ctrl+Shift+A, the menu): the pages themselves in a grid over the page, the phone's header on top (the count
/// in a rounded square with "Tabs", the mask for a private window, the close button). Sleeping tabs are dimmed; a click
/// opens a tab, its cross closes it.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<BrowserTab, FrameworkElement> _overviewCards = [];
    private TextBlock? _overviewCount;
    private WrapPanel? _overviewGrid;

    internal bool OverviewShowing => OverviewHost.Visibility == Visibility.Visible;
    internal int OverviewCardCount => _overviewCards.Count;

    internal void ShowAllTabs() => _ = ToggleOverviewAsync();

    internal async Task ToggleOverviewAsync()
    {
        if (OverviewShowing) { CloseOverview(); return; }
        MenuPopup.IsOpen = false;
        CloseDrawer();
        // A fresh picture of the page shown now, so its card is what you just saw.
        if (Active is { } now && now.View?.CoreWebView2 is { } core && !now.IsStartPage && !_private) await KeepPictureAsync(now, core, settle: false);
        OverviewHost.Child = BuildOverview();
        OverviewHost.Visibility = Visibility.Visible;
        SettingsHost.Visibility = Visibility.Collapsed;
        if (Active?.View is { } view) view.Visibility = Visibility.Collapsed; // the page cannot be drawn over: it steps aside
        OverviewHost.Opacity = 0;
        OverviewHost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Motion.Ms(160)));
        OverviewHost.Focus();
    }

    internal void CloseOverview()
    {
        if (!OverviewShowing) return;
        OverviewHost.Visibility = Visibility.Collapsed;
        OverviewHost.Child = null;
        _overviewCards.Clear();
        if (Active is { } tab)
        {
            if (tab.View is { } view && !IsSettingsUrl(tab.Url)) view.Visibility = Visibility.Visible;
            UpdateSettingsHost(tab);
            tab.View?.Focus();
        }
    }

    /// <summary>For tests: opens a tab from its card.</summary>
    internal async Task OpenFromOverviewAsync(BrowserTab tab)
    {
        CloseOverview();
        if (tab != Active) await ActivateAsync(tab);
    }

    private FrameworkElement BuildOverview()
    {
        _overviewCards.Clear();
        var root = new Grid { Background = UiKit.Brush("Bg"), Focusable = true, FocusVisualStyle = null };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        TextElement.SetForeground(root, UiKit.Brush("Text"));
        TextElement.SetFontFamily(root, (FontFamily)FindResource("UiFont"));
        root.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { CloseOverview(); e.Handled = true; } };

        // The phone's header: [count] Tabs in a pill, the mask beside it, the close button at the right.
        var head = new Grid { Height = 64 };
        var pills = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _overviewCount = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var square = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6), BorderBrush = UiKit.Brush("Text"), BorderThickness = new Thickness(2), Child = _overviewCount, Margin = new Thickness(0, 0, 10, 0) };
        var tabsPill = new Border { Background = UiKit.Brush("Surface3"), CornerRadius = new CornerRadius(20), Height = 40, Padding = new Thickness(12, 0, 16, 0) };
        var inPill = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        inPill.Children.Add(square);
        inPill.Children.Add(new TextBlock { Text = _private ? "Private" : "Tabs", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        tabsPill.Child = inPill;
        pills.Children.Add(tabsPill);
        if (!_private)
        {
            var mask = new Button { Style = (Style)FindResource("IconButton"), Content = "", Width = 48, Height = 40, Margin = new Thickness(8, 0, 0, 0), ToolTip = "New private window (Ctrl+Shift+N)" };
            mask.Click += (_, _) => { CloseOverview(); OpenPrivateWindow(); };
            pills.Children.Add(mask);
        }
        head.Children.Add(pills);
        var close = new Button { Style = (Style)FindResource("IconButton"), Content = "", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 16, 0), ToolTip = "Back to the page (Esc)" };
        close.Click += (_, _) => CloseOverview();
        head.Children.Add(close);
        root.Children.Add(head);

        // The cards: as many to a row as fit, the rows centred.
        const double cardW = 248, gap = 16;
        _overviewGrid = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 32) };
        var scroll = new ScrollViewer { Content = _overviewGrid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        scroll.SizeChanged += (_, e) =>
        {
            var columns = Math.Max(1, (int)((e.NewSize.Width - 48 + gap) / (cardW + gap)));
            _overviewGrid.Width = columns * (cardW + gap);
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var n = 0;
        foreach (var tab in _tabs)
        {
            var card = OverviewCard(tab, cardW, gap);
            _overviewCards[tab] = card;
            _overviewGrid.Children.Add(card);
            // They rise in, a few at a time.
            var delay = TimeSpan.FromMilliseconds(Math.Min(n++, 16) * 18);
            card.Opacity = 0;
            card.RenderTransform = new TranslateTransform(0, 12);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(tab.Life is TabLife.Suspended or TabLife.Discarded && tab != Active ? 0.55 : 1, Motion.Ms(260)) { BeginTime = delay });
            ((TranslateTransform)card.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Motion.Ms(320)) { BeginTime = delay, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        // A new tab, last.
        var add = new Button { Style = (Style)FindResource("GhostButton"), Width = cardW, Height = 156 + 40, Margin = new Thickness(0, 0, gap, gap), VerticalContentAlignment = VerticalAlignment.Center };
        var addInner = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        addInner.Children.Add(UiKit.Icon(0xE710, 24, "Text2"));
        addInner.Children.Add(new TextBlock { Text = "New tab", FontSize = 13, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
        add.Content = addInner;
        add.Click += async (_, _) => { CloseOverview(); await OpenTabAsync(null); };
        _overviewGrid.Children.Add(add);
        UpdateOverviewCount();
        return root;
    }

    private void UpdateOverviewCount() { if (_overviewCount is not null) _overviewCount.Text = _tabs.Count > 99 ? ":)" : _tabs.Count.ToString(); }

    private FrameworkElement OverviewCard(BrowserTab tab, double width, double gap)
    {
        var shown = tab == Active;
        var picture = new Border { Height = 156, CornerRadius = new CornerRadius(12), Background = UiKit.Brush("Surface2"), ClipToBounds = true, BorderThickness = new Thickness(shown ? 2 : 0), BorderBrush = UiKit.Brush("Text") };
        if (PictureOf(tab) is { } image)
            picture.Child = new Border { CornerRadius = new CornerRadius(10), Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top } };
        else
        {
            var none = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            none.Children.Add(UiKit.Icon(tab.IsStartPage ? 0xE710 : 0xE774, 22, "Text3"));
            none.Children.Add(new TextBlock { Text = tab.IsStartPage ? "New tab" : Host(tab.Url), FontSize = 12, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width - 32 });
            picture.Child = none;
        }
        var line = new Grid { Height = 40 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        UIElement mark = tab.Favicon is { } fav ? new Image { Source = fav, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center } : UiKit.Icon(0xE774, 14, "Text3");
        ((FrameworkElement)mark).Margin = new Thickness(4, 0, 8, 0);
        line.Children.Add(mark);
        var title = new TextBlock { Text = tab.DisplayTitle, FontSize = 13, FontWeight = shown ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(title, 1);
        line.Children.Add(title);
        var x = new Button { Style = (Style)FindResource("IconButton"), Content = "", Width = 32, Height = 32, FontSize = 16, ToolTip = "Close tab" };
        Grid.SetColumn(x, 2);
        line.Children.Add(x);
        var stack = new StackPanel { Width = width };
        stack.Children.Add(picture);
        stack.Children.Add(line);
        var card = new Border { Child = stack, Margin = new Thickness(0, 0, gap, gap), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tab.DisplayTitle };
        card.MouseEnter += (_, _) => picture.Background = UiKit.Brush("Surface3");
        card.MouseLeave += (_, _) => picture.Background = UiKit.Brush("Surface2");
        card.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, x)) return;
            await OpenFromOverviewAsync(tab);
        };
        x.Click += async (_, _) =>
        {
            if (_tabs.Count == 1) { CloseOverview(); await CloseTabAsync(tab); return; }
            await CloseTabAsync(tab);
            if (Active?.View is { } v) v.Visibility = Visibility.Collapsed; // still over the page
            var fade = new DoubleAnimation(0, Motion.Ms(160));
            fade.Completed += (_, _) => { _overviewGrid?.Children.Remove(card); _overviewCards.Remove(tab); UpdateOverviewCount(); };
            card.BeginAnimation(OpacityProperty, fade);
        };
        return card;

        static bool IsInside(DependencyObject d, DependencyObject parent)
        {
            for (var p = d; p is not null; p = VisualTreeHelper.GetParent(p)) if (p == parent) return true;
            return false;
        }
        static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : url;
    }

    /// <summary>A tab's picture (kept as a small JPEG), as an image to draw.</summary>
    private static BitmapImage? PictureOf(BrowserTab tab)
    {
        if (tab.Picture is not { } data || !data.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new System.IO.MemoryStream(Convert.FromBase64String(data[23..]));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }
}
