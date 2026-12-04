using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Spectra.Models;
using Spectra.Services;

namespace Spectra;

// Zen's "tab mode": the top bar slides up out of the way while you are in the page (which then has the whole window,
// edge to edge) and slides back down when the pointer touches the window's top edge, when you press Alt, Ctrl+L or F6,
// while one of its menus is open, and for the first second of a page loading. App windows hide it by default; normal
// windows can, from Settings or the ⋯ menu.
//
// The page is a window of its own (WebView2), which WPF cannot draw over or see the mouse through, so the bar folds its
// rows away (rather than floating over the page) and the pointer is followed by asking Windows where it is.
public partial class MainWindow
{
    private const double BarMs = 260;
    private const double HotZone = 22;     // px at the window's top: a small band, not just the very edge, brings the full bar down
    private const double LeaveMargin = 24; // px below the bar before the pointer counts as "in the page"

    private double _barTop = -1, _barTool;  // the rows' natural heights (as the layout set them)
    private double _reveal = 1;             // 0 = folded away, 1 = shown
    private double _revealFrom, _revealTo = 1;
    private DateTime _revealStart;
    private bool _revealAnimating;
    private DispatcherTimer? _barWatch;
    private DateTime _holdUntil;           // kept shown until then (Alt, loading)
    private DateTime _inPageSince = DateTime.MaxValue;
    private DateTime _hotSince = DateTime.MaxValue; // the pointer has rested in the top edge since then
    private string? _barHost;                       // the site the bar last showed itself for
    private const double HotDwellMs = 90;           // a pointer only passing over the top edge does not bring the bar
    private const double PillDwellMs = 600;         // resting on the floating caption buttons brings the full bar too, after a while
    private const double HideAfterMs = 400;         // the pointer away from the bar this long: it folds away
    private TranslateTransform? _barShiftTop, _barShiftTool;

    /// <summary>Whether this window folds its top bar away (app windows: on unless turned off; normal windows: off unless on).</summary>
    private bool HidesTopBar => !_fullscreen && (IsApp ? _settings.HideTopBarInApps : _settings.HideTopBar);

    private void InitTopBar()
    {
        Address.GotKeyboardFocus += (_, _) => RevealBar();
        MenuPopup.Opened += (_, _) => RevealBar();
        _barWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
        _barWatch.Tick += (_, _) => WatchPointer();
        Loaded += (_, _) => { ApplyBarMode(animate: false); _barWatch.Start(); };
        Closed += (_, _) => _barWatch.Stop();
    }

    /// <summary>Called after every layout (tab side, app mode, leaving full screen): the rows' heights are the bar's full size.</summary>
    private void CaptureBarHeights()
    {
        if (_fullscreen) return;
        _barTop = TopRow.Height.Value;
        _barTool = ToolbarRow.Height.Value;
        _barShiftTop ??= new TranslateTransform();
        _barShiftTool ??= new TranslateTransform();
        // The caption buttons take the row's full height, so their glyphs share the bar's centre line.
        // With tabs on top, a tab is 34 px under a 6 px gap: the glyphs drop by half that gap onto the tabs' centre line.
        var onTabsLine = !IsApp && _settings.TabSide == TabSide.Top;
        foreach (var b in CaptionButtons.Children.OfType<Button>())
        {
            b.Height = _barTop;
            b.Padding = new Thickness(0, onTabsLine ? 6 : 0, 0, 0);
        }
        TitleGrid.RenderTransform = _barShiftTop;
        ToolbarHost.RenderTransform = _barShiftTool;
        ApplyReveal(_reveal);
    }

    /// <summary>The setting changed (or the window opened): fold away or come back for good.</summary>
    internal void ApplyBarMode(bool animate = true)
    {
        if (_barTop < 0) CaptureBarHeights();
        if (HidesTopBar) { HoldBar(1000); }
        else AnimateReveal(1, animate);
    }

    internal static void ApplyBarModeEverywhere() { foreach (var w in EveryWindow) w.ApplyBarMode(); }

    private void RevealBar() { if (HidesTopBar) AnimateReveal(1, true); _inPageSince = DateTime.MaxValue; }

    /// <summary>Shows the bar and keeps it for a moment, whatever the pointer does.</summary>
    private void HoldBar(int ms)
    {
        if (!HidesTopBar) return;
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        if (until > _holdUntil) _holdUntil = until;
        AnimateReveal(1, true);
    }

    /// <summary>
    /// From RefreshToolbar: the bar shows for a moment only when the window moves to another site (so you see where you are),
    /// never for pages of the same site loading (the next song in a playlist, a video, a mail), which used to drop it all the time.
    /// </summary>
    private void NoteLoadingForBar()
    {
        if (Active is not { IsLoading: true } tab || tab.IsStartPage) return;
        var host = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? Media.MediaProbe.RootDomainOf(u.Host) : null;
        if (string.IsNullOrEmpty(host)) return;
        if (_barHost is not null && !host.Equals(_barHost, StringComparison.OrdinalIgnoreCase)) HoldBar(1200);
        _barHost = host;
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint p);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private void WatchPointer()
    {
        UpdateCaptionOverlay();
        if (!HidesTopBar)
        {
            if (_reveal < 1 && !_revealAnimating) AnimateReveal(1, true);
            return;
        }
        if (!IsVisible || WindowState == WindowState.Minimized || !GetCursorPos(out var c)) return;
        // The floating caption buttons: lit while the pointer is on them; resting there a while brings the full bar.
        if (_captionOverlay is { } overlay)
        {
            var onPill = _reveal <= 0.5 && overlay.InPill(new Point(c.X, c.Y), 1);
            if (overlay.Hot != onPill) overlay.SetHot(onPill);
            // (Not over its maximize button: resting there is how snap layouts open, and the bar coming down would end them.)
            if (onPill && !overlay.MaxScreenRect().Contains(c.X, c.Y))
            {
                if (_pillSince == DateTime.MaxValue) _pillSince = DateTime.UtcNow;
                else if ((DateTime.UtcNow - _pillSince).TotalMilliseconds >= PillDwellMs) RevealBar();
            }
            else _pillSince = DateTime.MaxValue;
        }
        Point top, bottomRight;
        try
        {
            top = Frame.PointToScreen(new Point(0, 0));
            bottomRight = Frame.PointToScreen(new Point(Frame.ActualWidth, Frame.ActualHeight));
        }
        catch (InvalidOperationException) { return; }
        var scale = (bottomRight.Y - top.Y) / Math.Max(1, Frame.ActualHeight); // pixels per DIP
        var insideX = c.X >= top.X && c.X <= bottomRight.X;
        var fromTop = (c.Y - top.Y) / scale; // DIPs below the window's top edge
        var busy = Address.IsKeyboardFocusWithin || MenuPopup.IsOpen || _findPopup?.IsOpen == true || DateTime.UtcNow < _holdUntil
                   || Mouse.Captured is not null; // (where the pointer is comes from Windows below: WPF's own "mouse over" stays set when the pointer leaves for snap layouts)

        var now = DateTime.UtcNow;
        // The top edge: the pointer has to rest there a moment (passing over it on the way somewhere else does nothing).
        var hot = insideX && fromTop >= -2 && fromTop <= HotZone && c.Y <= bottomRight.Y;
        if (hot)
        {
            // A button held (dragging by the strip, a double-click on it): the bar waits until it is let go.
            if (_hotSince == DateTime.MaxValue || (GetAsyncKeyState(0x01) & 0x8000) != 0) _hotSince = now;
            else if ((now - _hotSince).TotalMilliseconds >= HotDwellMs) RevealBar();
            return;
        }
        _hotSince = DateTime.MaxValue;
        // Shown and not in use: it folds away once the pointer is off the bar, wherever it went (into the page, another
        // screen, another program) and whether or not this window is in front, so it never stays down by itself.
        var full = _barTop + _barTool;
        var onBar = insideX && fromTop > -2 && fromTop <= full + LeaveMargin && c.Y <= bottomRight.Y;
        if (_revealTo > 0 && !onBar && !busy)
        {
            if (_inPageSince == DateTime.MaxValue) _inPageSince = now;
            else if ((now - _inPageSince).TotalMilliseconds > HideAfterMs) AnimateReveal(0, true);
        }
        else _inPageSince = DateTime.MaxValue;
    }

    private void AnimateReveal(double to, bool animate)
    {
        if (_barTop < 0) return;
        if (!animate || Motion.Reduced || !IsLoaded)
        {
            StopRevealAnimation();
            _revealTo = to;
            ApplyReveal(to);
            return;
        }
        if (Math.Abs(_revealTo - to) < 0.001 && (_revealAnimating || Math.Abs(_reveal - to) < 0.001)) return;
        _revealFrom = _reveal;
        _revealTo = to;
        _revealStart = DateTime.UtcNow;
        if (!_revealAnimating) { _revealAnimating = true; CompositionTarget.Rendering += OnRevealFrame; }
    }

    private void StopRevealAnimation()
    {
        if (!_revealAnimating) return;
        _revealAnimating = false;
        CompositionTarget.Rendering -= OnRevealFrame;
    }

    private void OnRevealFrame(object? sender, EventArgs e)
    {
        var t = Math.Min(1, (DateTime.UtcNow - _revealStart).TotalMilliseconds / BarMs);
        var eased = 1 - Math.Pow(1 - t, 3); // cubic ease-out: quick to start, settling softly
        ApplyReveal(_revealFrom + (_revealTo - _revealFrom) * eased);
        if (t >= 1) StopRevealAnimation();
    }

    /// <summary>Folds the rows to a share of their height; the bar's contents rise and fade with them.</summary>
    private void ApplyReveal(double r)
    {
        _reveal = r;
        if (_fullscreen || _barTop < 0) return;
        // Light motion: the rows (and so the page under them) change size once, not every frame. Coming down they open at
        // the start and the bar slides in from above; going up the bar slides away first and the rows close at the end.
        // In between only the bar's transform and opacity move, which costs the page nothing.
        var open = r > 0.001 || _revealTo > 0.5;
        var top = new GridLength(open ? _barTop : 0);
        var tool = new GridLength(open ? _barTool : 0);
        if (TopRow.Height != top) TopRow.Height = top;
        if (ToolbarRow.Height != tool) ToolbarRow.Height = tool;
        var lift = -(1 - r) * (_barTop + _barTool);
        if (_barShiftTop is not null) _barShiftTop.Y = lift;
        if (_barShiftTool is not null) _barShiftTool.Y = lift;
        TitleGrid.Opacity = ToolbarHost.Opacity = r < 0.02 ? 0 : 0.15 + 0.85 * r;
        TitleGrid.IsHitTestVisible = ToolbarHost.IsHitTestVisible = r > 0.5;
        // The caption area (window dragging) is there while the bar is (set only when it changes: it is a window message).
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            var caption = r > 0.5 ? _barTop : 0;
            if (Math.Abs(chrome.CaptionHeight - caption) > 0.1) chrome.CaptionHeight = caption;
        }
        // The floating caption buttons give way as the full bar (with its own) comes down, and come back as it folds.
        UpdateCaptionOverlay();
    }

    // ---- The grip while the bar is folded away: a drag strip along the top and floating caption buttons (CaptionOverlay) ----

    private Controls.CaptionOverlay? _captionOverlay;
    private DateTime _pillSince = DateTime.MaxValue;
    private Rect? _pageHole;            // the page cut away under the pill's maximize button (screen pixels), while the pill is lit
    private int _holeRun;

    /// <summary>The overlay shows while the bar is folded away and the window is on screen (not minimized, hidden, full screen).</summary>
    // The owner asked for the floating buttons to go: with the bar folded away, the full bar comes down from a small band at the
    // top instead (HotZone). The overlay is kept switched off rather than deleted, so it can come back as an option.
    private const bool UseCaptionOverlay = false;
    private bool WantsCaptionOverlay => UseCaptionOverlay &&
        IsLoaded && IsVisible && WindowState != WindowState.Minimized && HidesTopBar && _barTop > 0 && _reveal < 0.99 && Opacity > 0.01
        && new WindowInteropHelper(this).Handle != IntPtr.Zero;

    private void UpdateCaptionOverlay()
    {
        if (!WantsCaptionOverlay)
        {
            if (_captionOverlay is { IsVisible: true } gone)
            {
                gone.SetHot(false);
                gone.Hide();
            }
            return;
        }
        if (_captionOverlay is null)
        {
            _captionOverlay = new Controls.CaptionOverlay(this, () => OnMaximize(this, new RoutedEventArgs()));
            _captionOverlay.HotChanged += OnCaptionPillHot;
            new WindowInteropHelper(_captionOverlay).EnsureHandle(); // placed before it is first seen
        }
        var overlay = _captionOverlay;
        overlay.SetMaximized(WindowState == WindowState.Maximized);
        overlay.SetShown(Math.Clamp((1 - _reveal) * Opacity, 0, 1));
        if (_reveal > 0.5 && overlay.Hot) overlay.SetHot(false);
        overlay.Follow(Frame);
        if (!overlay.IsVisible)
        {
            overlay.Show();
            overlay.Follow(Frame);
        }
        // The window moved or changed size with the pill lit (dragged by the pill): the cut follows its maximize button.
        if (_pageHole is { } hole && overlay.MaxScreenRect() is { IsEmpty: false } now && now != hole) { _pageHole = now; CutActivePage(); }
    }

    /// <summary>
    /// The pill lit (the pointer on it): the page is cut away under its maximize button, so that spot is the browser window's
    /// own and Windows can open snap layouts from it. The lit pill is opaque, so the cut never shows; it closes once the pill
    /// has faded back.
    /// </summary>
    private async void OnCaptionPillHot(bool hot)
    {
        var run = ++_holeRun;
        if (hot)
        {
            await Task.Delay(Motion.Reduced ? 0 : 130); // once the pill has faded fully in over it
            if (run != _holeRun || _captionOverlay is not { Hot: true } overlay) return;
            if (overlay.MaxScreenRect() is { IsEmpty: false } r) { _pageHole = r; CutActivePage(); }
            return;
        }
        SetMaxHot(false);
        await Task.Delay(Motion.Reduced ? 0 : 220);
        if (run != _holeRun || _pageHole is null) return;
        _pageHole = null;
        CutActivePage();
    }

    private void CutActivePage()
    {
        foreach (var t in _tabs) if (t.View is { IsVisible: true } v) RoundPage(v);
    }

    /// <summary>The page's cut under the pill's maximize button, in the view's own pixels; null when there is none.</summary>
    private Native.Rect? PageHoleIn(FrameworkElement view)
    {
        if (_pageHole is not { } hole) return null;
        try
        {
            var o = view.PointToScreen(new Point(0, 0));
            return new Native.Rect
            {
                Left = (int)Math.Floor(hole.Left - o.X), Top = (int)Math.Floor(hole.Top - o.Y),
                Right = (int)Math.Ceiling(hole.Right - o.X), Bottom = (int)Math.Ceiling(hole.Bottom - o.Y),
            };
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>For tests and checks: the overlay's state (shown, lit, pill and maximize button on the screen).</summary>
    internal (bool Shown, bool Hot, Rect Pill, Rect Max) CaptionOverlayForTest() =>
        _captionOverlay is { } o ? (o.IsVisible, o.Hot, o.PillScreenRect(), o.MaxScreenRect()) : (false, false, Rect.Empty, Rect.Empty);

    private void OnMenuToggleTopBar(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        if (IsApp) _settings.HideTopBarInApps = !_settings.HideTopBarInApps;
        else _settings.HideTopBar = !_settings.HideTopBar;
        _settings.Commit();
        ApplyBarModeEverywhere();
    }

    private void FillTopBarMenu() =>
        MenuTopBarText.Text = HidesTopBar ? "Always show the top bar" : "Hide the top bar";

    // ---- Caption buttons: Spectra's own, with Windows 11's snap layouts on the maximize button ----
    // Windows opens the snap layouts flyout when it is told the pointer is over a maximize button (HTMAXBUTTON). The button
    // then gets no mouse messages of its own, so its hover and click are handled here from the non-client ones.

    private bool _maxHot, _maxPressed;

    private void HookCaptionButtons()
    {
        if (HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is { } source) source.AddHook(CaptionHook);
    }

    private IntPtr CaptionHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int HtMaxButton = 9;
        switch (msg)
        {
            case 0x0084: // WM_NCHITTEST
                // The bar's maximize button, or the floating pill's (which steps aside for this window over it).
                if (OverMaxButton(lParam) || OverPillMax(lParam)) { handled = true; return HtMaxButton; }
                break;
            case 0x0047: // WM_WINDOWPOSCHANGED: the floating caption buttons keep up with every move, as it happens
                if (_captionOverlay is { IsVisible: true }) UpdateCaptionOverlay();
                break;
            case 0x00A0: // WM_NCMOUSEMOVE
                SetMaxHot(wParam.ToInt32() == HtMaxButton);
                break;
            case 0x02A2: // WM_NCMOUSELEAVE
                SetMaxHot(false);
                _maxPressed = false;
                break;
            case 0x00A1: // WM_NCLBUTTONDOWN
                if (wParam.ToInt32() == HtMaxButton) { _maxPressed = true; handled = true; return IntPtr.Zero; }
                break;
            case 0x00A2: // WM_NCLBUTTONUP
                if (wParam.ToInt32() == HtMaxButton)
                {
                    handled = true;
                    if (_maxPressed) { _maxPressed = false; SetMaxHot(false); OnMaximize(MaxButton, new RoutedEventArgs()); }
                    return IntPtr.Zero;
                }
                break;
        }
        return IntPtr.Zero;
    }

    private bool OverMaxButton(IntPtr lParam)
    {
        if (_fullscreen || CaptionButtons.Visibility != Visibility.Visible || !MaxButton.IsVisible || !TitleGrid.IsHitTestVisible) return false;
        var l = lParam.ToInt64();
        var screen = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
        try
        {
            var p = MaxButton.PointFromScreen(screen);
            return p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    private bool OverPillMax(IntPtr lParam)
    {
        if (_pageHole is null || _captionOverlay is null) return false;
        var l = lParam.ToInt64();
        return _captionOverlay.OverMax(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
    }

    private void SetMaxHot(bool hot)
    {
        _captionOverlay?.SetMaxHot(hot && _captionOverlay.Hot);
        if (_maxHot == hot) return;
        _maxHot = hot;
        MaxButton.Tag = hot ? "hot" : null; // the caption button style lights up for it, as for the pointer
    }

    // ---- Scrollbars: none to be seen, in pages or in Spectra (scrolling works the same). "Show scrollbars" brings them back. ----

    private const string NoScrollbarsCss = "*{scrollbar-width:none!important}::-webkit-scrollbar{display:none!important;width:0!important;height:0!important}";
    internal const string NoScrollbarsScript =
        "(()=>{const add=()=>{if(document.getElementById('spectra-no-scrollbars'))return;const s=document.createElement('style');s.id='spectra-no-scrollbars';" +
        "s.textContent='" + NoScrollbarsCss + "';(document.head||document.documentElement).appendChild(s)};" +
        "if(document.documentElement)add();else new MutationObserver((m,o)=>{if(document.documentElement){o.disconnect();add()}}).observe(document,{childList:true});" +
        "document.addEventListener('DOMContentLoaded',add,{once:true});})();";
    private const string ShowScrollbarsNow = "document.getElementById('spectra-no-scrollbars')?.remove();";

    private static readonly ConditionalWeakTable<CoreWebView2, string> s_noScrollbarIds = new();

    internal static bool ScrollbarsHidden => s_settings?.ShowScrollbars != true;

    private static async void HideScrollbarsIn(CoreWebView2 core)
    {
        try
        {
            if (s_noScrollbarIds.TryGetValue(core, out _)) return;
            var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(NoScrollbarsScript);
            s_noScrollbarIds.AddOrUpdate(core, id);
        }
        catch { /* the page closed meanwhile */ }
    }

    private static void ShowScrollbarsIn(CoreWebView2 core)
    {
        try
        {
            if (s_noScrollbarIds.TryGetValue(core, out var id)) { core.RemoveScriptToExecuteOnDocumentCreated(id); s_noScrollbarIds.Remove(core); }
            _ = core.ExecuteScriptAsync(ShowScrollbarsNow);
        }
        catch { /* the page closed meanwhile */ }
    }

    /// <summary>The setting changed: every open page and Spectra's own lists follow at once.</summary>
    internal static void ApplyScrollbarsEverywhere()
    {
        ApplyScrollbarLook();
        foreach (var w in EveryWindow)
            foreach (var t in w._tabs)
                if (t.View?.CoreWebView2 is { } core)
                {
                    if (ScrollbarsHidden) { HideScrollbarsIn(core); _ = core.ExecuteScriptAsync(NoScrollbarsScript); }
                    else ShowScrollbarsIn(core);
                }
        Controls.PrismWidget.ApplyScrollbars();
    }

    private static Style? s_noScrollBarStyle;

    /// <summary>Spectra's own scrollbars (menus, panels, side tabs, settings) fold to nothing; the wheel and touch still scroll.</summary>
    internal static void ApplyScrollbarLook()
    {
        var resources = Application.Current.Resources;
        if (ScrollbarsHidden)
        {
            if (s_noScrollBarStyle is null)
            {
                var based = Application.Current.TryFindResource(typeof(System.Windows.Controls.Primitives.ScrollBar)) as Style; // the theme's slim one
                s_noScrollBarStyle = new Style(typeof(System.Windows.Controls.Primitives.ScrollBar), based);
                s_noScrollBarStyle.Setters.Add(new Setter(WidthProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(HeightProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(MinWidthProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(MinHeightProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(OpacityProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(IsHitTestVisibleProperty, false));
                s_noScrollBarStyle.Seal();
            }
            resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = s_noScrollBarStyle;
        }
        else resources.Remove(typeof(System.Windows.Controls.Primitives.ScrollBar));
    }

    // ---- Switching tabs: the page glides from one to the other ("Zen Glide") rather than snapping. ----
    // A web page is a window of its own that WPF cannot fade, so the fade is drawn with pictures of the two pages, laid
    // over where they show, and the real page takes over once it ends.

    private readonly ConditionalWeakTable<BrowserTab, BitmapSource> _lastShot = new();
    private Grid? _glideLayer;
    private int _glideRun;

    private static async Task<BitmapSource?> ShotOfAsync(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core || tab.View.ActualWidth < 10) return null;
        try
        {
            var stream = new MemoryStream();
            var capture = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
            if (await Task.WhenAny(capture, Task.Delay(90)) != capture)
            {
                // Never hold the switch up for a picture. The capture finishes on its own: its stream stays open until then (closing
                // it under the engine failed the capture, and that failure, never looked at, ended up in crash.log).
                _ = capture.ContinueWith(t => { _ = t.Exception; stream.Dispose(); }, TaskScheduler.Default);
                return null;
            }
            await capture;
            using var picture = stream;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    /// <summary>Takes a picture of the page being left (kept, so coming back to it glides too). Null: switch at once.</summary>
    private async Task<BitmapSource?> BeginGlideAsync(BrowserTab? from)
    {
        if (from is null || Motion.Reduced || OverviewShowing || from.View?.Visibility != Visibility.Visible) return null;
        var shot = await ShotOfAsync(from);
        if (shot is not null) _lastShot.AddOrUpdate(from, shot);
        return shot;
    }

    /// <summary>
    /// The new page is ready to show: the picture of the old one fades into the new one's last picture (or into the
    /// page's own colour), then the real page appears where its picture was.
    /// </summary>
    private async Task GlideAsync(BitmapSource outgoing, BrowserTab to)
    {
        if (to.View is not { } view) return;
        var run = ++_glideRun;
        _lastShot.TryGetValue(to, out var incoming);
        if (_glideLayer is null)
        {
            _glideLayer = new Grid { IsHitTestVisible = false, ClipToBounds = true };
            Grid.SetColumn(_glideLayer, 1);
            ((Grid)Pages.Parent).Children.Add(_glideLayer);
        }
        _glideLayer.Children.Clear();
        _glideLayer.Margin = Pages.Margin;
        _glideLayer.Background = (Brush)FindResource("Surface1");
        var under = new Image { Source = incoming, Stretch = Stretch.Fill, Opacity = incoming is null ? 0 : 1 };
        var over = new Image { Source = outgoing, Stretch = Stretch.Fill };
        _glideLayer.Children.Add(under);
        _glideLayer.Children.Add(over);
        _glideLayer.Visibility = Visibility.Visible;
        view.Visibility = Visibility.Hidden; // the real page waits under its picture
        over.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        await Task.Delay(185);
        if (run != _glideRun) return; // another switch took over
        // Still the one to show (not hidden meanwhile by Settings, the tab grid or another switch): the real page takes over.
        if (Active == to && !OverviewShowing && view.Visibility == Visibility.Hidden) view.Visibility = Visibility.Visible;
        // The page draws its first frame, then the pictures go.
        await Task.Delay(30);
        if (run != _glideRun) return;
        _glideLayer.Visibility = Visibility.Collapsed;
        _glideLayer.Children.Clear();
    }

    // ---- App windows: the title fades from one page's to the next. ----

    private void SetAppTitle(string text)
    {
        if (AppTitle.Text == text) return;
        if (Motion.Reduced || string.IsNullOrEmpty(AppTitle.Text) || !IsLoaded) { AppTitle.Text = text; return; }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110)) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            AppTitle.Text = text;
            AppTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        };
        AppTitle.BeginAnimation(OpacityProperty, fadeOut);
    }
}
