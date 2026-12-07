using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Vireo;
using Vireo.Models;
using Vireo.Services;

namespace Vireo.Controls;

public partial class TabHeader : UserControl
{
    private static readonly Duration Quick = new(TimeSpan.FromMilliseconds(140));
    private bool _hover;
    private bool _active;
    private Storyboard? _spin;
    private TabSide _side = TabSide.Top;
    private bool _compact;

    public BrowserTab Tab { get; }
    /// <summary>For the self-test: the mark shown on the tab (speaker, muted, camera…), or "".</summary>
    internal string MarkForTest => Badge.Visibility == Visibility.Visible ? Badge.Text : "";

    /// <summary>
    /// Zen-style (the window is on Mica): every tab is a rounded pill floating on the see-through frame, the shown one a soft
    /// pill of light, rather than a tab joined to the toolbar.
    /// </summary>
    public bool Floating { get; set; }

    public event Action<BrowserTab>? Selected;
    public event Action<BrowserTab>? CloseRequested;
    public event Action<BrowserTab>? DuplicateRequested;
    public event Action<BrowserTab>? PinToggled;
    public event Action<BrowserTab>? CloseOthersRequested;
    public event Action<BrowserTab>? CloseRightRequested;
    /// <summary>The tab is being dragged; the point is where the mouse is, relative to the tab strip.</summary>
    public event Action<BrowserTab, Point>? Dragged;
    /// <summary>The tab is being dragged; the point is on the screen (pixels); "outside" when it has left its tab strip.</summary>
    public event Action<BrowserTab, Point, bool>? DragMoving;
    /// <summary>The tab was let go after a drag; the point is on the screen (pixels); "outside" when away from its tab strip.</summary>
    public event Action<BrowserTab, Point, bool>? DragEnded;
    public event Action<BrowserTab>? MoveToWindowRequested;
    /// <summary>Whether "Move to new window" makes sense (not for the only tab, not in a private window).</summary>
    public Func<bool>? CanMoveToWindow { get; set; }
    /// <summary>"Open as app window": the tab's site in a window of its own (see MainWindow.Apps.cs).</summary>
    public event Action<BrowserTab>? OpenAsAppRequested;
    public Func<bool>? CanOpenAsApp { get; set; }
    /// <summary>The speaker on the tab, or "Mute tab" / "Unmute tab".</summary>
    public event Action<BrowserTab>? MuteToggled;
    /// <summary>"Mute site" (true) / "Unmute site" (false).</summary>
    public event Action<BrowserTab, bool>? MuteSiteRequested;
    public Func<bool>? IsSiteMuted { get; set; }
    public Func<bool>? CanMuteSite { get; set; }
    /// <summary>The recording mark on the tab was clicked: the site's controls (stop, allow, block).</summary>
    public event Action<BrowserTab>? CaptureClicked;

    private Point? _press;
    private readonly TranslateTransform _lift = new();

    /// <summary>The tab being shown (its pill is drawn by the tab strip, which glides it from tab to tab).</summary>
    public bool IsActive => _active;
    public CornerRadius PillCorners => Root.CornerRadius;
    /// <summary>
    /// The shown tab's colour. In the top row it is the toolbar's (File Explorer's tabs: the shown tab and the bar under it are
    /// one piece); elsewhere a soft pill (Mica) or the toolbar's grey.
    /// </summary>
    public Color PillColor => InTopRow ? Color("TabLayerColor")
        : Floating ? (Color)(TryFindResource("TabActiveColor") ?? Color("Surface1Color")) : Color("Surface1Color");
    /// <summary>In the tab row above the toolbar: joined to it, with curved feet, and a thin line between the other tabs.</summary>
    public bool InTopRow => _side == TabSide.Top;
    /// <summary>Under the mouse (the tab strip leaves out the lines beside it).</summary>
    public bool IsHovered => _hover;
    private bool _dragging;

    public TabHeader(BrowserTab tab)
    {
        InitializeComponent();
        Tab = tab;
        Root.Background = new SolidColorBrush(Colors.Transparent);
        HoverFill.Background = new SolidColorBrush(Colors.Transparent);
        Root.RenderTransform = _lift;
        Tab.PropertyChanged += OnTabChanged;
        Refresh();
        SetupContextMenu();
        Unloaded += (_, _) => Tab.PropertyChanged -= OnTabChanged;
    }

    /// <summary>
    /// Shapes the tab for where the tab strip sits. Top and bottom tabs are rounded on the outside edge;
    /// side tabs are rounded rows, and in compact form show only their icon.
    /// </summary>
    public void ApplyLayout(TabSide side, bool compact)
    {
        _side = side;
        _compact = compact;
        var vertical = side is TabSide.Left or TabSide.Right;
        (Height, Margin, Root.CornerRadius) = side switch
        {
            // Pills floating on the frame, in a row or in a list.
            // Signal: the shown tab joins the toolbar (square where they meet).
            TabSide.Bottom when Floating => (32.0, new Thickness(0, 2, 4, 6), new CornerRadius(8)),
            TabSide.Top => (34.0, new Thickness(0, 6, 0, 0), new CornerRadius(8, 8, 0, 0)),
            TabSide.Bottom => (34.0, new Thickness(0, 0, 0, 6), new CornerRadius(0, 0, 8, 8)),
            _ when Floating => (36.0, new Thickness(6, 2, 6, 2), new CornerRadius(8)),
            _ => (double.NaN, new Thickness(6, 1, 6, 1), new CornerRadius(10)),
        };
        AccentBar.Visibility = vertical && !Floating ? Visibility.Visible : Visibility.Collapsed; // Zen marks the tab by its pill alone
        AccentBar.HorizontalAlignment = side == TabSide.Right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        AccentBar.Margin = side == TabSide.Right ? new Thickness(0, 0, -8, 0) : new Thickness(-8, 0, 0, 0);
        var small = vertical && compact;
        IconCol.Width = small ? new GridLength(1, GridUnitType.Star) : new GridLength(18);
        TitleCol.Width = small ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        CloseCol.Width = small ? new GridLength(0) : new GridLength(22);
        IconHost.HorizontalAlignment = small ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Root.Padding = small ? new Thickness(0) : new Thickness(10, 0, 6, 0);
        Title.Visibility = Close.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    /// <summary>Marks this as the tab being shown. The change fades rather than snaps.</summary>
    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        UpdateVisibilityForWidth(ActualWidth);
        ApplyLook();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        UpdateVisibilityForWidth(info.NewSize.Width);
    }

    private void UpdateVisibilityForWidth(double w)
    {
        if (_side is TabSide.Top or TabSide.Bottom && w > 0)
        {
            if (w < 42)
            {
                Title.Visibility = Visibility.Collapsed;
                Close.Visibility = Visibility.Collapsed;
                IconHost.HorizontalAlignment = HorizontalAlignment.Center;
                Root.Padding = new Thickness(0);
            }
            else if (w < 150)
            {
                // Narrow: the title keeps the room; the cross shows on the tab shown and under the mouse.
                Title.Visibility = Visibility.Visible;
                Close.Visibility = _active || _hover ? Visibility.Visible : Visibility.Collapsed;
                IconHost.HorizontalAlignment = HorizontalAlignment.Left;
                Root.Padding = new Thickness(8, 0, 4, 0);
            }
            else
            {
                Title.Visibility = Visibility.Visible;
                Close.Visibility = Visibility.Visible;
                IconHost.HorizontalAlignment = HorizontalAlignment.Left;
                Root.Padding = new Thickness(10, 0, 6, 0);
            }
        }
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        Title.Text = Tab.DisplayTitle;
        System.Windows.Automation.AutomationProperties.SetName(this, Tab.DisplayTitle);
        Favicon.Source = Tab.Favicon;
        Favicon.Visibility = Tab.Favicon is not null && !Tab.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        FallbackIcon.Visibility = Tab.Favicon is null && !Tab.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        SetSpinning(Tab.IsLoading);

        var asleep = Tab.Life is TabLife.Suspended or TabLife.Discarded;
        // Recording first (camera, else screen, else microphone), then muted, playing, pinned (E718). A sleeping tab has no mark of
        // its own: it is drawn dimmed (ApplyLook), which costs no room.
        var badgeWas = Badge.Visibility == Visibility.Visible ? Badge.Text : "";
        var sound = SoundRules.Mark(Tab.IsPlayingAudio, Tab.IsMuted, Tab.Capturing);
        Badge.Text = sound switch
        {
            TabSound.Recording => Tab.Capturing.HasFlag(CaptureKind.Camera) ? Glyph.Camera : Tab.Capturing.HasFlag(CaptureKind.Screen) ? Glyph.Screen : Glyph.Mic,
            TabSound.Muted => Glyph.Muted,
            TabSound.Playing => Glyph.Speaker,
            _ => Tab.IsPinned ? ((char)0xE718).ToString() : "",
        };
        Badge.Foreground = (Brush)FindResource(sound == TabSound.Recording ? "Text" : "Text3");
        Badge.Cursor = sound == TabSound.None ? null : Cursors.Hand;
        Badge.ToolTip = sound switch
        {
            TabSound.Recording => $"{SoundRules.Using(Tab.Capturing)}. Click for this site's controls.",
            TabSound.Muted => "Unmute tab",
            TabSound.Playing => "Mute tab",
            _ => null,
        };
        Badge.Visibility = Badge.Text.Length > 0 && !(_compact && _side is TabSide.Left or TabSide.Right) ? Visibility.Visible : Visibility.Collapsed;
        // A mark appearing (or changing) lands like a droplet (Motion.Pop; instant when reduced).
        if (Badge.Visibility == Visibility.Visible && badgeWas != Badge.Text && IsLoaded) Motion.Pop(Badge, 300);
        var note = sound switch { TabSound.Recording => "\n" + SoundRules.Using(Tab.Capturing), TabSound.Muted => "\nMuted", TabSound.Playing => "\nPlaying sound", _ => "" };
        ToolTip = asleep ? $"{Tab.DisplayTitle}\nAsleep to save memory. Click to wake it." : (Tab.IsPinned ? $"{Tab.DisplayTitle} (Pinned)" : Tab.DisplayTitle) + note;
        UpdateVisibilityForWidth(ActualWidth);
        ApplyLook();
    }

    private void SetSpinning(bool on)
    {
        Spinner.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && _spin is null)
        {
            // A flowing current, not a mechanical spin: each turn surges through its middle and eases at the ends without
            // ever stopping (the curve's slope is the same at both ends, so turns join seamlessly). With fewer animations in
            // Windows it turns at an even pace.
            var turn = Motion.Reduced
                ? new DoubleAnimationUsingKeyFrames { Duration = Motion.Ms(900), RepeatBehavior = RepeatBehavior.Forever, KeyFrames = { new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)), new LinearDoubleKeyFrame(360, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(900))) } }
                : new DoubleAnimationUsingKeyFrames { Duration = Motion.Ms(1150), RepeatBehavior = RepeatBehavior.Forever, KeyFrames = { new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)), new SplineDoubleKeyFrame(360, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1150)), new KeySpline(0.35, 0.15, 0.65, 0.85)) } };
            _spin = new Storyboard();
            Storyboard.SetTarget(turn, Spinner);
            Storyboard.SetTargetProperty(turn, new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
            _spin.Children.Add(turn);
            _spin.Begin(this, true);
        }
        else if (!on && _spin is not null)
        {
            _spin.Stop(this);
            _spin = null;
        }
    }

    private void ApplyLook()
    {
        var asleep = Tab.Life is TabLife.Suspended or TabLife.Discarded;
        // The shown tab is a lifted pill of light on the frame; others only glow faintly under the mouse.
        // The shown tab is the toolbar's colour (they read as one piece); others only take a soft tone under the mouse.
        // In a tab strip the shown tab's pill is the strip's (it glides between tabs); elsewhere the tab draws its own.
        var back = _active ? (Parent is TabStrip ? Colors.Transparent : PillColor) : _hover && !InTopRow ? Color("HoverColor") : Colors.Transparent;
        Animate(Root.Background, SolidColorBrush.ColorProperty, back);
        Animate(HoverFill.Background, SolidColorBrush.ColorProperty, _hover && !_active && InTopRow ? Color("HoverColor") : Colors.Transparent);
        // Under the mouse a tab lifts a little, as if floating up through water (not in the top row, where it sits on the bar).
        var lift = _hover && !_active && !InTopRow && !Motion.Reduced ? -1.0 : 0.0;
        _lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(lift, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        // In the top row the other tabs' names step back a little, so the shown tab reads first.
        Title.Foreground = (Brush)FindResource(_active ? "Text" : InTopRow && !_hover ? "Text3" : "Text2");
        Title.FontWeight = _active ? FontWeights.Medium : FontWeights.Normal;
        Title.Opacity = asleep && !_active ? 0.55 : 1;
        Favicon.Opacity = asleep && !_active ? 0.55 : 1;
        Animate(AccentBar, OpacityProperty, _active ? 1.0 : 0.0);
        // In the top row every tab has its cross (as in File Explorer); elsewhere the shown one and the one under the mouse.
        Animate(Close, OpacityProperty, (_active || _hover || InTopRow) && Close.Visibility == Visibility.Visible ? 1.0 : 0.0);
    }

    private Color Color(string key) => (Color)(TryFindResource(key) ?? UiKit.Find(key));

    private static void Animate(Animatable target, DependencyProperty property, object to)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (to is Color c) target.BeginAnimation(property, new ColorAnimation(c, Quick) { EasingFunction = ease });
        else target.BeginAnimation(property, new DoubleAnimation((double)to, Quick) { EasingFunction = ease });
    }

    private static void Animate(UIElement target, DependencyProperty property, double to)
    {
        var anim = new DoubleAnimation(to, Quick) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        target.BeginAnimation(property, anim);
    }

    private void OnEnter(object sender, MouseEventArgs e) { _hover = true; UpdateVisibilityForWidth(ActualWidth); ApplyLook(); (Parent as UIElement)?.InvalidateVisual(); }
    private void OnLeave(object sender, MouseEventArgs e) { _hover = false; UpdateVisibilityForWidth(ActualWidth); ApplyLook(); (Parent as UIElement)?.InvalidateVisual(); }
    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        Selected?.Invoke(Tab);
        if (Parent is IInputElement strip) { _press = e.GetPosition(strip); _dragging = false; CaptureMouse(); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_press is not { } start || e.LeftButton != MouseButtonState.Pressed || Parent is not IInputElement strip) return;
        var at = e.GetPosition(strip);
        // A small wobble while clicking is not a drag.
        if (!_dragging && Math.Abs(at.X - start.X) < 6 && Math.Abs(at.Y - start.Y) < 6) return;
        _dragging = true;
        var outside = IsOutside(strip, at);
        if (!outside) Dragged?.Invoke(Tab, at);
        Opacity = outside ? 0.45 : 1;
        DragMoving?.Invoke(Tab, PointToScreen(e.GetPosition(this)), outside);
    }

    /// <summary>Well away from the strip (below it into the page, or outside the window).</summary>
    private static bool IsOutside(IInputElement strip, Point at)
    {
        if (strip is not FrameworkElement f) return false;
        var zone = new Rect(f.RenderSize);
        zone.Inflate(40, 40);
        return !zone.Contains(at);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var wasDragging = _dragging;
        _press = null;
        _dragging = false;
        Opacity = 1;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (wasDragging && Parent is IInputElement strip)
            DragEnded?.Invoke(Tab, PointToScreen(e.GetPosition(this)), IsOutside(strip, e.GetPosition(strip)));
    }

    /// <summary>Moving the tab in the strip takes it out of the tree for a moment, which drops the mouse; this takes it back.</summary>
    internal void KeepDragging()
    {
        if (_press is not null && Mouse.LeftButton == MouseButtonState.Pressed) CaptureMouse();
    }
    private void OnUp(object sender, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Middle) CloseRequested?.Invoke(Tab); }

    /// <summary>The mark on the tab: a click on the speaker mutes or unmutes, on the recording mark shows the site's controls.</summary>
    private void OnBadgeDown(object sender, MouseButtonEventArgs e)
    {
        switch (SoundRules.Mark(Tab.IsPlayingAudio, Tab.IsMuted, Tab.Capturing))
        {
            case TabSound.Recording: CaptureClicked?.Invoke(Tab); break;
            case TabSound.Muted or TabSound.Playing: MuteToggled?.Invoke(Tab); break;
            default: return; // the pin: a click on it is a click on the tab
        }
        e.Handled = true; // not a click on the tab (no drag, no selecting it behind the menu)
    }
    private void OnClose(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(Tab);

    private void SetupContextMenu()
    {
        // WPF only opens a menu that is already set when the right-click arrives (its own handler picks the target before
        // ours runs), so a menu built here from nothing missed the first right-click. One menu is set up front and its
        // items are rebuilt each time it opens, so they always show the tab's current state.
        var menu = new ContextMenu();
        ContextMenu = menu;
        ContextMenuOpening += (_, _) =>
        {
            menu.Items.Clear();
            var reload = new MenuItem { Header = "Reload", InputGestureText = Vireo.Services.Shortcuts.Label("reload") };
            reload.Click += (_, _) => { if (Tab.View?.CoreWebView2 is { } c) c.Reload(); };
            var duplicate = new MenuItem { Header = "Duplicate tab" };
            duplicate.Click += (_, _) => DuplicateRequested?.Invoke(Tab);
            var toWindow = new MenuItem { Header = "Move to new window", IsEnabled = CanMoveToWindow?.Invoke() == true };
            toWindow.Click += (_, _) => MoveToWindowRequested?.Invoke(Tab);
            var asApp = new MenuItem { Header = "Open as app window", IsEnabled = CanOpenAsApp?.Invoke() == true };
            asApp.Click += (_, _) => OpenAsAppRequested?.Invoke(Tab);
            var pin = new MenuItem { Header = Tab.IsPinned ? "Unpin tab" : "Pin tab" };
            pin.Click += (_, _) => { PinToggled?.Invoke(Tab); Refresh(); };
            var mute = new MenuItem { Header = Tab.IsMuted ? "Unmute tab" : "Mute tab" };
            mute.Click += (_, _) => MuteToggled?.Invoke(Tab);
            var siteMuted = IsSiteMuted?.Invoke() == true;
            var muteSite = new MenuItem { Header = siteMuted ? "Unmute site" : "Mute site", IsEnabled = CanMuteSite?.Invoke() == true };
            muteSite.Click += (_, _) => MuteSiteRequested?.Invoke(Tab, !siteMuted);
            var close = new MenuItem { Header = "Close", InputGestureText = Vireo.Services.Shortcuts.Label("closetab") };
            close.Click += (_, _) => CloseRequested?.Invoke(Tab);
            var closeOthers = new MenuItem { Header = "Close other tabs" };
            closeOthers.Click += (_, _) => CloseOthersRequested?.Invoke(Tab);
            var closeRight = new MenuItem { Header = "Close tabs to the right" };
            closeRight.Click += (_, _) => CloseRightRequested?.Invoke(Tab);

            menu.Items.Add(reload);
            menu.Items.Add(duplicate);
            menu.Items.Add(toWindow);
            menu.Items.Add(asApp);
            menu.Items.Add(pin);
            menu.Items.Add(mute);
            menu.Items.Add(muteSite);
            menu.Items.Add(new Separator());
            menu.Items.Add(close);
            menu.Items.Add(closeOthers);
            menu.Items.Add(closeRight);
        };
    }
}
