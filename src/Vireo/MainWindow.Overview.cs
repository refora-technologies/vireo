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
    private const double OverviewCardWidth = 248, OverviewGap = 16;
    private readonly Dictionary<BrowserTab, FrameworkElement> _overviewCards = [];
    private TextBlock? _overviewCount;
    private WrapPanel? _overviewGrid;

    internal bool OverviewShowing => OverviewHost.Visibility == Visibility.Visible;
    internal int OverviewCardCount => _overviewCards.Count;

    internal void ShowAllTabs() => _ = ToggleOverviewAsync();

    private readonly Dictionary<BrowserTab, Border> _overviewPictures = [];
    private Grid? _overviewRoot;
    private Canvas? _overviewLayer;
    private BrowserTab? _shotOf;
    private BitmapSource? _shot;
    private bool _overviewMoving;
    internal string OverviewFlight { get; private set; } = "";

    /// <summary>
    /// Opens All tabs the way the phone does: the page shrinks into its own card (a picture of it, taken now, flies from
    /// the page to the card) while the other cards rise in around it. Again, or Esc, goes back the same way.
    /// </summary>
    internal async Task ToggleOverviewAsync()
    {
        // Asked again while it is still opening (Esc pressed quickly): it goes back as soon as it has landed.
        if (_overviewMoving) { if (OverviewShowing) _backAfterOpening = true; return; }
        if (OverviewShowing) { await ZoomIntoAsync(Active); return; }
        MenuPopup.IsOpen = false;
        CloseDrawer();
        _overviewMoving = true;
        try
        {
            // A picture of the page as it is now, full size (for the flight) and small (for its card).
            (_shotOf, _shot) = (Active, Active is { } now ? await CapturePageAsync(now) : null);
            OverviewHost.Child = BuildOverview();
            OverviewHost.Opacity = 1;
            OverviewHost.Visibility = Visibility.Visible;
            SettingsHost.Visibility = Visibility.Collapsed;
            OverviewHost.Focus();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded); // laid out, so the cards have places
            if (Active?.View is { } view) view.Visibility = Visibility.Collapsed; // the page steps aside: its picture is in its place now
            if (_overviewRoot is { } grid) Keyboard.Focus(grid); // keys (Esc) come here now, not to the hidden page
            await ZoomOutAsync();
        }
        finally { _overviewMoving = false; }
        if (_backAfterOpening) { _backAfterOpening = false; await ZoomIntoAsync(Active); }
    }

    private bool _backAfterOpening;

    /// <summary>The page's picture shrinks from the whole page into its card; the header and the other cards come in.</summary>
    private async Task ZoomOutAsync()
    {
        if (_overviewRoot is null || _overviewLayer is null) return;
        var target = Active is { } a && _overviewPictures.TryGetValue(a, out var pic) ? pic : null;
        target?.BringIntoView();
        _overviewRoot.UpdateLayout();
        OverviewFlight = target is null ? "no card" : _shot is null ? "no picture" : Motion.Reduced ? "animations off in Windows" : "flew";
        if (target is null || _shot is null || Motion.Reduced)
        {
            foreach (var p in _overviewPictures.Values) p.Opacity = 1;
            return;
        }
        target.Opacity = 0;
        var to = target.TransformToAncestor(_overviewRoot).Transform(new Point(0, 0));
        var fly = Flyer(_shot, _overviewRoot.ActualWidth, _overviewRoot.ActualHeight);
        _overviewLayer.Children.Add(fly);
        await Fly(fly, new Rect(0, 0, _overviewRoot.ActualWidth, _overviewRoot.ActualHeight), new Rect(to, new Size(target.ActualWidth, target.ActualHeight)), 380);
        target.Opacity = 1;
        _overviewLayer.Children.Remove(fly);
    }

    /// <summary>A card's picture grows from the card to the whole page, then that tab is shown.</summary>
    private async Task ZoomIntoAsync(BrowserTab? tab)
    {
        if (_overviewMoving || !OverviewShowing) return;
        _overviewMoving = true;
        try
        {
            if (tab is not null && tab != Active) _ = ActivateAsync(tab); // it starts waking now; its page stays under the grid until the flight lands
            if (tab is not null && _overviewRoot is not null && _overviewLayer is not null && _overviewPictures.TryGetValue(tab, out var pic) && !Motion.Reduced
                && (tab == _shotOf && _shot is not null ? _shot : PictureOf(tab)) is { } image)
            {
                var from = pic.TransformToAncestor(_overviewRoot).Transform(new Point(0, 0));
                var fly = Flyer(image, pic.ActualWidth, pic.ActualHeight);
                _overviewLayer.Children.Add(fly);
                pic.Opacity = 0;
                // The rest steps back as the picture grows.
                foreach (var child in _overviewRoot.Children.OfType<UIElement>().Where(c => c != _overviewLayer))
                    child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Motion.Ms(200)));
                await Fly(fly, new Rect(from, new Size(pic.ActualWidth, pic.ActualHeight)), new Rect(0, 0, _overviewRoot.ActualWidth, _overviewRoot.ActualHeight), 340);
            }
            CloseOverview();
        }
        finally { _overviewMoving = false; }
    }

    private static Border Flyer(ImageSource image, double width, double height) => new()
    {
        Width = width, Height = height, CornerRadius = new CornerRadius(12), IsHitTestVisible = false,
        Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top },
    };

    /// <summary>Moves and sizes a picture from one place to another, decelerating as the phone's springs do.</summary>
    private static Task Fly(FrameworkElement fly, Rect from, Rect to, double ms)
    {
        var done = new TaskCompletionSource();
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        var d = Motion.Ms(ms);
        Canvas.SetLeft(fly, from.X); Canvas.SetTop(fly, from.Y);
        var x = new DoubleAnimation(from.X, to.X, d) { EasingFunction = ease };
        x.Completed += (_, _) => done.TrySetResult();
        fly.BeginAnimation(Canvas.LeftProperty, x);
        fly.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(from.Y, to.Y, d) { EasingFunction = ease });
        fly.BeginAnimation(WidthProperty, new DoubleAnimation(from.Width, to.Width, d) { EasingFunction = ease });
        fly.BeginAnimation(HeightProperty, new DoubleAnimation(from.Height, to.Height, d) { EasingFunction = ease });
        return done.Task;
    }

    /// <summary>
    /// A picture of a tab's page: full size for the flight, and (outside private windows) small for its card. Shrinking and
    /// saving happen off the window's thread.
    /// </summary>
    private async Task<BitmapSource?> CapturePageAsync(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core || !tab.View.IsVisible || IsSettingsUrl(tab.Url)) return null;
        try
        {
            using var shot = new System.IO.MemoryStream();
            await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Jpeg, shot);
            var bytes = shot.ToArray();
            var keep = !_private && !tab.IsStartPage;
            var (full, small) = await Task.Run(() =>
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new System.IO.MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                string? thumb = null;
                if (keep)
                {
                    var scaled = new TransformedBitmap(image, new ScaleTransform(480.0 / Math.Max(1, image.PixelWidth), 480.0 / Math.Max(1, image.PixelWidth)));
                    var encoder = new JpegBitmapEncoder { QualityLevel = 72 };
                    encoder.Frames.Add(BitmapFrame.Create(scaled));
                    using var smallStream = new System.IO.MemoryStream();
                    encoder.Save(smallStream);
                    thumb = "data:image/jpeg;base64," + Convert.ToBase64String(smallStream.ToArray());
                }
                return ((BitmapSource)image, thumb);
            });
            if (small is not null) tab.Picture = small;
            return full;
        }
        catch { return null; }
    }

    internal void CloseOverview()
    {
        if (!OverviewShowing) return;
        OverviewHost.Visibility = Visibility.Collapsed;
        OverviewHost.Child = null;
        _overviewCards.Clear();
        _overviewPictures.Clear();
        _overviewRoot = null;
        _overviewLayer = null;
        _overviewScroll = null;
        _shredButton = null;
        _shot = null;
        if (Active is { } tab)
        {
            if (tab.View is { } view && !IsSettingsUrl(tab.Url)) view.Visibility = Visibility.Visible;
            UpdateSettingsHost(tab);
            FocusPage(tab.View);
        }
    }

    /// <summary>Opens a tab from its card (the card grows into the page).</summary>
    internal async Task OpenFromOverviewAsync(BrowserTab tab)
    {
        await ZoomIntoAsync(tab);
        if (tab != Active) await ActivateAsync(tab);
    }

    private FrameworkElement BuildOverview()
    {
        _overviewCards.Clear();
        _overviewPictures.Clear();
        var root = new Grid { Background = UiKit.Brush("Bg"), Focusable = true, FocusVisualStyle = null };
        _overviewRoot = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        TextElement.SetForeground(root, UiKit.Brush("Text"));
        TextElement.SetFontFamily(root, (FontFamily)FindResource("UiFont"));
        root.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { _ = ZoomIntoAsync(Active); e.Handled = true; } };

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
            var mask = new Button { Style = (Style)FindResource("IconButton"), Content = "", Width = 48, Height = 40, Margin = new Thickness(8, 0, 0, 0), ToolTip = Shortcuts.Tip("New private window", "private") };
            mask.Click += (_, _) => { CloseOverview(); OpenPrivateWindow(); };
            pills.Children.Add(mask);
        }
        head.Children.Add(pills);
        if (!_private)
        {
            var shred = ShredButton();
            shred.HorizontalAlignment = HorizontalAlignment.Left;
            shred.Margin = new Thickness(16, 0, 0, 0);
            head.Children.Add(shred);
        }
        var close = new Button { Style = (Style)FindResource("IconButton"), Content = "", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 16, 0), ToolTip = "Back to the page (Esc)" };
        close.Click += (_, _) => _ = ZoomIntoAsync(Active);
        head.Children.Add(close);
        root.Children.Add(head);

        // The cards: as many to a row as fit, the rows centred.
        const double cardW = OverviewCardWidth, gap = OverviewGap;
        _overviewGrid = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 32) };
        // Housekeeping, only when there is some: the same page open twice, tabs untouched for days. Suggested, never done by itself.
        var content = new StackPanel();
        if (TidyRow(() => { if (OverviewShowing) { OverviewHost.Child = BuildOverview(); OverviewHost.Focus(); } }) is { } tidy) content.Children.Add(tidy);
        content.Children.Add(_overviewGrid);
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _overviewScroll = scroll;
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
            var delay = TimeSpan.FromMilliseconds(80 + Math.Min(n++, 16) * 18);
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
        // The layer the pictures fly in, over everything.
        _overviewLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        Grid.SetRowSpan(_overviewLayer, 2);
        root.Children.Add(_overviewLayer);
        return root;
    }

    private void UpdateOverviewCount() { if (_overviewCount is not null) _overviewCount.Text = _tabs.Count > 99 ? ":)" : _tabs.Count.ToString(); }

    private FrameworkElement OverviewCard(BrowserTab tab, double width, double gap)
    {
        var shown = tab == Active;
        var picture = new Border { Height = 156, CornerRadius = new CornerRadius(12), Background = UiKit.Brush("Surface2"), ClipToBounds = true, BorderThickness = new Thickness(shown ? 2 : 0), BorderBrush = UiKit.Brush("Text") };
        if ((tab == _shotOf && _shot is not null ? _shot : PictureOf(tab)) is { } image)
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
        _overviewPictures[tab] = picture;
        var stack = new StackPanel { Width = width };
        stack.Children.Add(picture);
        stack.Children.Add(line);
        var card = new Border { Child = stack, Margin = new Thickness(0, 0, gap, gap), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tab.DisplayTitle };
        card.MouseEnter += (_, _) => picture.Background = UiKit.Brush("Surface3");
        card.MouseLeave += (_, _) => picture.Background = UiKit.Brush("Surface2");
        card.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, x)) return;
            await ZoomIntoAsync(tab);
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
