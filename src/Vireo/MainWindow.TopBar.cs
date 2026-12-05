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
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Zen's "tab mode": the top bar slides up out of the way while you are in the page (which then has the whole window,
// edge to edge) and slides back down when the pointer rests in a small band at the window's top, when you press Alt,
// Ctrl+L or F6, while one of its menus is open, and for a moment when the window moves to another site. App windows hide
// it by default; normal windows can, from Settings or the ⋯ menu.
//
// It pushes the page down as it comes (nothing of the page is hidden under it) and gives the room back as it goes. While the
// bar is hidden the page reaches up to the window's top (the bar is laid out at its full size and moved up out of the
// window). As it slides, the page (a window of its own, WebView2) is only moved, never resized: a page laid out again on
// every frame of the slide would stutter. Once the bar is down, the page takes its place below it (one resize); as it
// goes, the page first takes the window's full height again (one resize) and then slides up with it. The pointer over the
// page is followed by asking Windows where it is (WPF cannot see the mouse through the page).
public partial class MainWindow
{
    private const double BarMs = 260;
    private const double HotZone = 40;     // DIPs at the window's top that bring the bar down (deeper ones after a longer rest)
    private const double EdgeZone = 8;     // the band right at the top: the bar comes almost at once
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
    private const double HotDwellMs = 60;           // at the very top: a pointer only passing over it does not bring the bar
    private const double DeepDwellMs = 260;         // lower in the band (a site's own top buttons are there): a real rest
    private const double PillDwellMs = 600;         // resting on the floating caption buttons brings the full bar too, after a while
    private const double HideAfterMs = 400;         // the pointer away from the bar this long: it folds away
    private readonly TranslateTransform _barSlide = new(); // the bar (and what is behind it) moved up out of the window
    private readonly TranslateTransform _bodyPush = new(); // the page (and the side tabs) pushed down by the bar while it slides
    private bool _barOverPage;                              // laid out to come down over the page (the bar hidden)
    private double _barCutDip;                              // how far down the window the bar covers the page now

    /// <summary>The bar's full height (its rows as laid out), none in full screen.</summary>
    private double BarFull => _fullscreen ? 0 : TopRow.Height.Value + ToolbarRow.Height.Value;

    /// <summary>Whether this window folds its top bar away (app windows: on unless turned off; normal windows: off unless on).</summary>
    private bool HidesTopBar => !_fullscreen && (IsApp ? _settings.HideTopBarInApps : _settings.HideTopBar);

    private void InitTopBar()
    {
        Address.GotKeyboardFocus += (_, _) => RevealBar();
        MenuPopup.Opened += (_, _) => RevealBar();
        _barWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
        Body.RenderTransform = _bodyPush;
        _barWatch.Tick += (_, _) => WatchPointer();
        Loaded += (_, _) => { ApplyBarMode(animate: false); UpdateBarWatch(); };
        // Watched (about 30 times a second) only while it can matter: the bar is folded away and the window is on screen.
        IsVisibleChanged += (_, _) => UpdateBarWatch();
        StateChanged += (_, _) => UpdateBarWatch();
        // Moved to a screen with other scaling: the page keeps its size in WPF units (so no SizeChanged), but its cut is in
        // pixels and is made again for the new scaling (otherwise the old one clips the page and misses the bar).
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, CutActivePage);
        Closed += (_, _) => _barWatch.Stop();
    }

    /// <summary>Called after every layout (tab side, app mode, leaving full screen): the rows' heights are the bar's full size.</summary>
    private void CaptureBarHeights()
    {
        if (_fullscreen) return;
        _barTop = TopRow.Height.Value;
        _barTool = ToolbarRow.Height.Value;
        // The caption buttons take the row's full height, so their glyphs share the bar's centre line.
        // With tabs on top, a tab is 34 px under a 6 px gap: the glyphs drop by half that gap onto the tabs' centre line.
        var onTabsLine = !IsApp && _settings.TabSide == TabSide.Top;
        foreach (var b in CaptionButtons.Children.OfType<Button>())
        {
            b.Height = _barTop;
            b.Padding = new Thickness(0, onTabsLine ? 6 : 0, 0, 0);
        }
        BarBack.RenderTransform = TitleGrid.RenderTransform = ToolbarHost.RenderTransform = _barSlide;
        ApplyReveal(_reveal);
    }

    /// <summary>The setting changed (or the window opened): fold away or come back for good.</summary>
    private void UpdateBarWatch()
    {
        if (_barWatch is null) return;
        var want = HidesTopBar && IsVisible && WindowState != WindowState.Minimized;
        if (want && !_barWatch.IsEnabled) _barWatch.Start();
        else if (!want && _barWatch.IsEnabled) _barWatch.Stop();
    }

    internal void ApplyBarMode(bool animate = true)
    {
        UpdateBarWatch();
        if (_barTop < 0) CaptureBarHeights();
        if (HidesTopBar)
        {
            ApplyReveal(_reveal); // laid out over the page at once (the page takes the whole window now, never while sliding)
            HoldBar(1000);
        }
        else
        {
            // Always shown: the bar is back in its own rows above the page, as it always was (no slide: the page moves once).
            StopRevealAnimation();
            _revealTo = 1;
            ApplyReveal(1);
        }
    }

    /// <summary>
    /// Lays the window out for the bar to come down over the page (the page reaching up to the window's top, under the bar's
    /// rows, the bar drawn above it), or back to the bar in its own rows above the page.
    /// </summary>
    private void SetBarOverPage(bool on)
    {
        if (_barOverPage == on) return;
        _barOverPage = on;
        Grid.SetRow(Body, on ? 0 : 2);
        Grid.SetRowSpan(Body, on ? 3 : 1);
        foreach (var e in new UIElement[] { BarBack, TitleGrid, ToolbarHost }) Panel.SetZIndex(e, on ? 1 : 0);
        BarBack.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        // The frame's own colour behind the bar (Mica cannot be drawn over the page, a private window keeps its violet).
        BarBack.Background = _private ? Background : (Brush)FindResource("FrameBrush");
        if (!on) _barSlide.Y = 0;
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
            if (_barOverPage || _reveal < 1) { StopRevealAnimation(); _revealTo = 1; ApplyReveal(1); }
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
        // The top: the pointer has to rest there a moment (passing over it on the way somewhere else does nothing). Right at
        // the edge (or above it, on a window that reaches past the screen's top) a short rest; lower in the band, where a
        // site has its own top buttons, a longer one. Measured from the screen's top too, so a maximized window's band is
        // not cut short by the part of the window beyond the screen.
        var screenTop = Native.ScreenOf(new WindowInteropHelper(this).Handle)?.Bounds.Y ?? int.MinValue;
        var fromEdge = Math.Min(fromTop, (c.Y - Math.Max(top.Y, screenTop)) / scale);
        var hot = insideX && fromTop >= -2 && fromEdge <= HotZone && c.Y <= bottomRight.Y && _revealTo < 1;
        if (hot)
        {
            // A button held (dragging by the strip, a double-click on it): the bar waits until it is let go.
            if (_hotSince == DateTime.MaxValue || (GetAsyncKeyState(0x01) & 0x8000) != 0) _hotSince = now;
            else if ((now - _hotSince).TotalMilliseconds >= (fromEdge <= EdgeZone ? HotDwellMs : DeepDwellMs)) RevealBar();
            return;
        }
        _hotSince = DateTime.MaxValue;
        // Shown and not in use: it folds away once the pointer is off the bar, wherever it went (into the page, another
        // screen, another program) and whether or not this window is in front, so it never stays down by itself.
        var full = BarFull;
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
        ApplyReveal(_revealFrom + (_revealTo - _revealFrom) * BarOverlay.Ease(t)); // quick to start, settling softly
        if (t >= 1)
        {
            StopRevealAnimation();
            ApplyReveal(_revealTo); // at rest: down, the page takes its place below the bar (one resize)
            if (_revealTo >= 1) ReplaceBarPopups(); // the suggestions or menu opened while it was still coming down
        }
    }

    /// <summary>
    /// Brings the bar down to a share of its height, pushing the page down just as far: both are moved (the page's window
    /// only moved, not resized). Down and at rest, the bar sits in its rows above the page, as when it is always shown.
    /// </summary>
    private void ApplyReveal(double r)
    {
        _reveal = r;
        if (_barTop < 0) return;
        var full = BarFull;
        var hides = HidesTopBar && full > 0;
        var over = hides && (r < 0.999 || _revealAnimating); // sliding or folded: the page reaches up under the bar's rows
        var wasOver = _barOverPage;
        SetBarOverPage(over);
        var top = _fullscreen ? 0 : TopRow.Height.Value;
        _barSlide.Y = over ? BarOverlay.Shift(r, full) : 0;
        var push = over ? BarOverlay.CoveredHeight(r, full) : 0;
        if (Math.Abs(push - _bodyPush.Y) > 0.01 || wasOver != over)
        {
            _bodyPush.Y = push;
            // The page's window follows its element's place only after a layout pass: one is asked for (nothing is resized).
            foreach (var t in _tabs) if (t.View is { IsVisible: true } v) v.InvalidateArrange();
        }
        TitleGrid.Opacity = ToolbarHost.Opacity = 1;
        TitleGrid.IsHitTestVisible = ToolbarHost.IsHitTestVisible = !over || r > 0.5;
        // The caption area (window dragging) is the part of the top row that has come down.
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
            chrome.CaptionHeight = over ? BarOverlay.CaptionHeight(r, top, full) : top;
        var cut = 0.0; // pushed, not covered: nothing of the page is cut away
        if (Math.Abs(cut - _barCutDip) > 0.001)
        {
            _barCutDip = cut;
            CutActivePage();
        }
        // The floating caption buttons give way as the full bar (with its own) comes down, and come back as it folds.
        UpdateCaptionOverlay();
    }

    /// <summary>The page's cut along its top under the bar that has come down over it, in the view's own pixels; 0 for none.</summary>
    private int BarCutIn(FrameworkElement view)
    {
        if (_barCutDip <= 0 || !_barOverPage || _fullscreen) return 0;
        try
        {
            var barBottom = Frame.PointToScreen(new Point(0, _barCutDip)).Y;
            var pageTop = view.PointToScreen(new Point(0, 0)).Y;
            var dpi = VisualTreeHelper.GetDpi(view);
            return BarOverlay.CutPixels(barBottom, pageTop, (int)Math.Ceiling(view.ActualHeight * dpi.DpiScaleY));
        }
        catch (InvalidOperationException) { return 0; }
    }

    /// <summary>Popups opened from the bar while it was moving are placed again where it came to rest.</summary>
    private void ReplaceBarPopups()
    {
        foreach (var p in new[] { _suggest, MenuPopup })
            if (p is { IsOpen: true })
            {
                var x = p.HorizontalOffset;
                p.HorizontalOffset = x + 0.01;
                p.HorizontalOffset = x;
            }
    }

    /// <summary>For tests and checks: how far the bar has come down (0 to 1), whether it is over the page, and the page's cut.</summary>
    internal (double Reveal, bool OverPage, double CutDip) BarForTest() => (_reveal, _barOverPage, _barCutDip);
    internal void RevealBarForTest(bool down) { if (down) HoldBar(2500); else { _holdUntil = default; AnimateReveal(0, true); } }
    internal double BarPushForTest => _bodyPush.Y;
    /// <summary>The window's inside top and the full bar's bottom, in screen pixels (for the self-test).</summary>
    internal (double Top, double BarBottom) BarEdgesForTest()
    {
        var t = Frame.PointToScreen(new Point(0, 0)).Y;
        return (t, Frame.PointToScreen(new Point(0, BarFull)).Y);
    }

    // ---- The grip while the bar is folded away: a drag strip along the top and floating caption buttons (CaptionOverlay) ----

    private Controls.CaptionOverlay? _captionOverlay;
    private DateTime _pillSince = DateTime.MaxValue;
    private Rect? _pageHole;            // the page cut away under the pill's maximize button (screen pixels), while the pill is lit
    private int _holeRun;

    /// <summary>The overlay shows while the bar is folded away and the window is on screen (not minimized, hidden, full screen).</summary>
    // The floating buttons are gone: with the bar folded away, the full bar comes down from a small band at the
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

    // ---- Caption buttons: Vireo's own, with Windows 11's snap layouts on the maximize button ----
    // Windows opens the snap layouts flyout when it is told the pointer is over a maximize button (HTMAXBUTTON). The button
    // then gets no mouse messages of its own, so its hover and click are handled here from the non-client ones.

    private bool _maxHot, _maxPressed;

    private void HookCaptionButtons()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (HwndSource.FromHwnd(hwnd) is not { } source) return;
        source.AddHook(CaptionHook);
        Native.RefreshFrame(hwnd); // the frame is worked out again, now with Windows' resize border at the sides and bottom
    }

    /// <summary>
    /// WM_NCCALCSIZE: the window's inside is all of it but Windows' own resize border at the left, right and bottom, as in
    /// other browsers. That border is invisible: the window still looks edge to edge, and can be resized from just outside
    /// it, even where the page (a window of its own, which takes the mouse right to its edge) meets the window's edge. A
    /// maximized window's border falls off the screen. The top stays Vireo's (its tabs reach the top; see TopEdge).
    /// </summary>
    private static void FitClientArea(IntPtr hwnd, IntPtr lParam)
    {
        var r = System.Runtime.InteropServices.Marshal.PtrToStructure<Native.Rect>(lParam); // the first rectangle either way
        var (x, y) = Native.ResizeFrame(hwnd);
        r.Left += x; r.Right -= x; r.Bottom -= y;
        if (r.Right < r.Left) r.Right = r.Left;
        if (r.Bottom < r.Top) r.Bottom = r.Top;
        System.Runtime.InteropServices.Marshal.StructureToPtr(r, lParam, false);
    }

    /// <summary>Over Windows' resize border (outside the inside): which edge or corner, as Windows numbers them; 0 elsewhere.</summary>
    private int SideEdge(IntPtr hwnd, IntPtr lParam)
    {
        if (WindowState != WindowState.Normal) return 0;
        var l = lParam.ToInt64();
        int px = (short)(l & 0xFFFF), py = (short)((l >> 16) & 0xFFFF);
        if (!Native.TryWindowRect(hwnd, out var w)) return 0;
        var (x, y) = Native.ResizeFrame(hwnd);
        var left = px < w.Left + x; var right = px >= w.Right - x; var bottom = py >= w.Bottom - y;
        // The corners are generous (a frame's width up the side), as Windows' own are.
        var low = py >= w.Bottom - 2 * y;
        if (bottom || (low && (left || right)))
            return left ? 16 /* HTBOTTOMLEFT */ : right ? 17 /* HTBOTTOMRIGHT */ : 15 /* HTBOTTOM */;
        return left ? 10 /* HTLEFT */ : right ? 11 /* HTRIGHT */ : 0;
    }

    private IntPtr CaptionHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int HtMaxButton = 9;
        switch (msg)
        {
            case 0x0083: // WM_NCCALCSIZE
                if (!_fullscreen) { FitClientArea(hwnd, lParam); handled = true; return IntPtr.Zero; }
                break;
            case 0x0084: // WM_NCHITTEST
                // The window's top edge resizes it, over the tabs and the window buttons too (they reach the very top), and
                // Windows' border beside its other edges.
                var edge = TopEdge(lParam);
                if (edge == 0) edge = SideEdge(hwnd, lParam);
                if (edge > 0) { handled = true; return edge; }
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

    /// <summary>
    /// The resize band along the window's top (HTTOP, or a top corner), where WindowChrome's own band loses to the tabs and
    /// window buttons that take clicks right up to the edge. 0 elsewhere, and when the window is maximized or full screen.
    /// </summary>
    private int TopEdge(IntPtr lParam)
    {
        if (WindowState != WindowState.Normal || _fullscreen || ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize) return 0;
        var l = lParam.ToInt64();
        Point p;
        try { p = PointFromScreen(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF))); }
        catch (InvalidOperationException) { return 0; }
        const double Band = 5, Corner = 12;
        if (p.Y < 0 || p.Y >= Band || p.X < 0 || p.X >= ActualWidth) return 0;
        return p.X < Corner ? 13 /* HTTOPLEFT */ : p.X >= ActualWidth - Corner ? 14 /* HTTOPRIGHT */ : 12 /* HTTOP */;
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

    // ---- Scrollbars: none to be seen, in pages or in Vireo (scrolling works the same). "Show scrollbars" brings them back. ----

    private const string NoScrollbarsCss = "*{scrollbar-width:none!important}::-webkit-scrollbar{display:none!important;width:0!important;height:0!important}";
    // Two ways in, as sites differ: a stylesheet made in script and adopted by the document (a site's security policy that
    // forbids added <style> elements does not stop it; mkvdrama.net has such a policy), and a <style> element (for pages
    // where adopting is not possible). Adopted again once the page has loaded, in case the site set its own list.
    internal const string NoScrollbarsScript =
        "(()=>{const css='" + NoScrollbarsCss + "';" +
        "const adopt=()=>{try{const d=document;let sh=window.__vireoNoBars;if(!sh){sh=new CSSStyleSheet();sh.replaceSync(css);window.__vireoNoBars=sh}" +
        "if(!d.adoptedStyleSheets.includes(sh))d.adoptedStyleSheets=[...d.adoptedStyleSheets,sh]}catch(e){}};" +
        "const add=()=>{adopt();if(document.getElementById('vireo-no-scrollbars'))return;const s=document.createElement('style');s.id='vireo-no-scrollbars';" +
        "s.textContent=css;(document.head||document.documentElement).appendChild(s)};" +
        "if(document.documentElement)add();else new MutationObserver((m,o)=>{if(document.documentElement){o.disconnect();add()}}).observe(document,{childList:true});" +
        "document.addEventListener('DOMContentLoaded',add,{once:true});addEventListener('load',adopt,{once:true});})();";
    internal const string ShowScrollbarsNow =
        "document.getElementById('vireo-no-scrollbars')?.remove();" +
        "if(window.__vireoNoBars)document.adoptedStyleSheets=document.adoptedStyleSheets.filter(s=>s!==window.__vireoNoBars);";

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
            RunQuietly(core, ShowScrollbarsNow);
        }
        catch { /* the page closed meanwhile */ }
    }

    /// <summary>The setting changed: every open page and Vireo's own lists follow at once.</summary>
    internal static void ApplyScrollbarsEverywhere()
    {
        ApplyScrollbarLook();
        foreach (var w in EveryWindow)
            foreach (var t in w._tabs)
                if (t.View?.CoreWebView2 is { } core)
                {
                    if (ScrollbarsHidden) { HideScrollbarsIn(core); RunQuietly(core, NoScrollbarsScript); }
                    else ShowScrollbarsIn(core);
                }
        Controls.PrismWidget.ApplyScrollbars();
    }

    private static Style? s_noScrollBarStyle;

    /// <summary>Vireo's own scrollbars (menus, panels, side tabs, settings) fold to nothing; the wheel and touch still scroll.</summary>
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

    // ---- Switching tabs: the new page glides in over the old one rather than snapping ("Zen Glide"). ----
    // A web page is a window of its own that WPF cannot fade or move, so the glide is drawn with pictures of the two pages,
    // laid over where they show, and the real page takes over once it ends.
    //
    // No flash: a page out of sight draws nothing, and shown as it was, its empty colour came up for a moment before its
    // first frame (and the window's own colour showed while the pictures were still on their way). So the next page is
    // shown first with nothing of it to be seen (its window cut to nothing), draws there, and its picture is taken from
    // that; the pictures are on screen before the old page goes; and the real page comes in only once it has drawn.

    private Grid? _glideLayer;
    private Image? _glideNext;
    private readonly ConditionalWeakTable<BrowserTab, BitmapSource> _lastShot = new();
    private readonly List<BrowserTab> _shotOrder = [];
    private int _glideRun;

    /// <summary>Pages shown but cut to nothing while they draw their first frame (see above).</summary>
    private static readonly HashSet<Microsoft.Web.WebView2.Wpf.WebView2> s_heldOut = [];
    internal static int PagesHeldOut => s_heldOut.Count; // for the self-test: none once switching has settled

    private static void HoldOut(Microsoft.Web.WebView2.Wpf.WebView2 view)
    {
        s_heldOut.Add(view);
        if (view.Handle != IntPtr.Zero) Native.ShowNothingOf(view.Handle);
    }

    /// <summary>The page held out of sight takes its place (its usual shape again).</summary>
    private void LetIn(Microsoft.Web.WebView2.Wpf.WebView2 view)
    {
        if (s_heldOut.Remove(view)) RoundPage(view);
    }

    /// <summary>A page got ready for a switch that did not happen goes back out of sight.</summary>
    private void PutAway(BrowserTab tab)
    {
        if (tab.View is not { } view || !s_heldOut.Contains(view)) return;
        view.Visibility = Visibility.Collapsed;
        s_heldOut.Remove(view);
        if (view.CoreWebView2 is { } core) TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Low);
    }

    /// <summary>
    /// Gets the page ready to show: shown with nothing of it to be seen, it draws a frame, and then (if asked) its picture
    /// is taken. Drawn: false when it did not draw in time (it is then shown as it is), or has no engine yet.
    /// </summary>
    private async Task<(bool Drawn, BitmapSource? Picture)> PrepareAsync(BrowserTab tab, bool picture)
    {
        if (tab.View is not { } view || view.CoreWebView2 is not { } core || view.Handle == IntPtr.Zero || OverviewShowing) return (false, null);
        HoldOut(view);
        try
        {
            if (core.IsSuspended)
            {
                if (ControllerOf(view) is { } controller) controller.IsVisible = true;
                core.Resume();
            }
        }
        catch { /* resumed as it shows */ }
        TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Normal);
        view.Visibility = Visibility.Visible;
        if (!await FrameDrawnAsync(core)) return (false, null);
        return (true, picture ? await ShotOfAsync(tab) : null);
    }

    /// <summary>Whether the page drew a frame (two of its animation frames passed) within the time given.</summary>
    private static async Task<bool> FrameDrawnAsync(CoreWebView2 core, int ms = 250)
    {
        try
        {
            var frame = core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                "{\"expression\":\"new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r(1))))\",\"awaitPromise\":true,\"silent\":true}");
            if (await Task.WhenAny(frame, Task.Delay(ms)) != frame)
            {
                _ = frame.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return false;
            }
            await frame;
            return true;
        }
        catch { return false; }
    }

    private static async Task<BitmapSource?> ShotOfAsync(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core || tab.View.ActualWidth < 10) return null;
        try
        {
            var stream = new MemoryStream();
            var capture = core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
            if (await Task.WhenAny(capture, Task.Delay(130)) != capture)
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

    /// <summary>A picture of the page being left, to glide from. Null: switch at once (reduced motion, or it was slow to take).</summary>
    private async Task<BitmapSource?> BeginGlideAsync(BrowserTab? from)
    {
        if (from is null || Motion.Reduced || OverviewShowing || from.View?.Visibility != Visibility.Visible) return null;
        var shot = await ShotOfAsync(from);
        if (shot is not null)
        {
            // Kept, for coming back to it when its fresh picture is slow to take. Only the last two pages left keep theirs.
            _lastShot.AddOrUpdate(from, shot);
            _shotOrder.Remove(from);
            _shotOrder.Add(from);
            while (_shotOrder.Count > 2) { _lastShot.Remove(_shotOrder[0]); _shotOrder.RemoveAt(0); }
        }
        return shot;
    }

    /// <summary>The picture kept from when this tab was last left, if any (see BeginGlideAsync).</summary>
    private BitmapSource? KeptShotOf(BrowserTab tab) => _lastShot.TryGetValue(tab, out var shot) ? shot : null;

    /// <summary>Waits until WPF has drawn this many frames (so what was just laid out is on screen), or a moment at most.</summary>
    private static async Task FramesDrawnAsync(int frames = 2)
    {
        var done = new TaskCompletionSource();
        var left = frames;
        void OnFrame(object? sender, EventArgs e) { if (--left <= 0) done.TrySetResult(); }
        CompositionTarget.Rendering += OnFrame;
        try { await Task.WhenAny(done.Task, Task.Delay(100)); }
        finally { CompositionTarget.Rendering -= OnFrame; }
    }

    /// <summary>
    /// Lays the old page's picture where the page shows, under the old page (unseen until it goes). Done as soon as the
    /// picture is taken, so it has had time to reach the screen by then. Returns this glide's number.
    /// </summary>
    private int LayGlide(BitmapSource outgoing)
    {
        if (_glideLayer is null)
        {
            _glideLayer = new Grid { IsHitTestVisible = false, ClipToBounds = true };
            Grid.SetColumn(_glideLayer, 1);
            ((Grid)Pages.Parent).Children.Add(_glideLayer);
        }
        ++_glideRun;
        _glideLayer.Children.Clear();
        _glideLayer.Margin = Pages.Margin;
        _glideLayer.Background = (Brush)FindResource("Surface1");
        _glideNext = null;
        _glideLayer.Children.Add(new Image { Source = outgoing, Stretch = Stretch.Fill });
        _glideLayer.Visibility = Visibility.Visible;
        _glideLaid = Environment.TickCount64;
        return _glideRun;
    }

    private long _glideLaid;

    /// <summary>
    /// The new page's picture joins the old one's (waiting, unseen), and this waits until both are on screen, under the old
    /// page, which can then go without anything else showing for a moment (at least a few frames since the first was laid).
    /// </summary>
    private async Task ReadyGlideAsync(BitmapSource incoming)
    {
        if (_glideLayer is null) return;
        _glideNext = new Image
        {
            Source = incoming, Stretch = Stretch.Fill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { new ScaleTransform(), new TranslateTransform() } },
        };
        _glideLayer.Children.Add(_glideNext);
        if (Environment.TickCount64 - _glideLaid < 60) await FramesDrawnAsync(3); // laid a few frames ago already: on screen
    }

    /// <summary>No glide (or a glide given up): the pictures go, and a glide still running stops where it is.</summary>
    private void EndGlide()
    {
        ++_glideRun;
        if (_glideLayer is null) return;
        _glideLayer.Visibility = Visibility.Collapsed;
        _glideLayer.Children.Clear();
        _glideNext = null;
    }

    /// <summary>
    /// The glide: the new page comes in over the old one from the side of its tab (from the right for a tab further right,
    /// from below for one further down), settling from a touch larger as it fades in. It is a touch larger by just enough
    /// that its edges never come short of the page's (nothing shows around it). Then the real page, already drawn and the
    /// same as its picture, takes its place.
    /// </summary>
    private async Task GlideAsync(BrowserTab to, int direction, bool vertical)
    {
        if (to.View is not { } view || _glideLayer is null || _glideNext is not { } next) return;
        var run = _glideRun;
        var group = (TransformGroup)next.RenderTransform;
        var scale = (ScaleTransform)group.Children[0];
        var slide = (TranslateTransform)group.Children[1];
        var size = vertical ? _glideLayer.ActualHeight : _glideLayer.ActualWidth;
        var shift = Math.Min(14, size * 0.02);
        var grown = 1 + 2 * (shift + 1) / Math.Max(1, size);
        var ms = 240.0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        next.CacheMode = new BitmapCache();
        next.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(ms * 0.7)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(grown, 1, Motion.Ms(ms)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(grown, 1, Motion.Ms(ms)) { EasingFunction = ease });
        slide.BeginAnimation(vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty,
            new DoubleAnimation(direction * shift, 0, Motion.Ms(ms)) { EasingFunction = ease });
        await Task.Delay((int)ms + 10);
        if (run != _glideRun) return; // another switch took over
        // Still the one to show (not hidden meanwhile by Settings, the tab grid or another switch): the real page takes over.
        if (Active == to && !OverviewShowing) LetIn(view);
        // The page is on top now; the pictures under it go once that is on screen.
        await FramesDrawnAsync();
        if (run != _glideRun) return;
        _glideLayer.Visibility = Visibility.Collapsed;
        _glideLayer.Children.Clear();
        _glideNext = null;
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
