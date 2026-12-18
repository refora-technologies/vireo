using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using static Vireo.Host.Win32;

namespace Vireo.Host;

/// <summary>
/// One of Vireo's windows, the way browsers make theirs: a plain Windows window whose whole inside is drawn by Windows'
/// compositor (<see cref="Composition"/>), from visuals the engine fills (web pages and Vireo's own interface, itself a web
/// page). Vireo draws nothing itself, so nothing can be left half drawn, stale or see-through.
/// <para>
/// The frame is the browser's own, as in other browsers: no title bar from Windows (the tabs reach the top), with Windows'
/// invisible resize border on the sides and bottom, its shadow, rounded corners, dark or light frame, and snap layouts from
/// Vireo's own maximize button. Sizes are in device-independent units (1/96 inch) like the rest of Vireo, kept right on
/// every monitor as the window moves between monitors with different scaling.
/// </para>
/// </summary>
public class Surface
{
    private const string ClassName = "VireoWindow";
    private static readonly WndProc s_proc = StaticProc; // held for as long as Vireo runs: Windows calls it
    private static readonly Dictionary<IntPtr, Surface> s_surfaces = [];
    private static bool s_registered;
    private static IntPtr s_icon, s_smallIcon;

    private DesktopWindowTarget? _target;
    private bool _revealed;
    private bool _closing, _closed;
    private WindowState _lastState = WindowState.Normal;
    private uint _dpi = 96;
    private bool _trackingLeave, _trackingNcLeave;

    public Surface()
    {
        Dispatcher = Dispatcher.CurrentDispatcher;
        Compositor = Composition.Compositor;
        Root = Compositor.CreateContainerVisual();
        Root.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        Backdrop = Compositor.CreateSpriteVisual();
        Backdrop.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        Root.Children.InsertAtBottom(Backdrop);
        Input = new InputRouter(this);
    }

    // ---- What the window is made of ----

    public IntPtr Handle { get; private set; }
    public Dispatcher Dispatcher { get; }
    public Compositor Compositor { get; }
    /// <summary>The window's whole inside: its visuals are what it shows, back to front.</summary>
    public ContainerVisual Root { get; }
    /// <summary>The window's own colour, at the very back (clear when Windows draws a material such as Mica there).</summary>
    public SpriteVisual Backdrop { get; }
    /// <summary>Where the mouse, touch, pen and keyboard go (Vireo's interface or the page under them).</summary>
    public InputRouter Input { get; }

    /// <summary>Pixels per device-independent unit on the window's monitor (1 at 100% scaling, 1.5 at 150%).</summary>
    public double Scale => _dpi / 96.0;

    /// <summary>
    /// What Windows should do at a point inside the window (pixels from its inside's top left): <see cref="HTCAPTION"/> to drag
    /// it, <see cref="HTMAXBUTTON"/> (snap layouts) and the other caption buttons, or <see cref="HTCLIENT"/>. Vireo's interface
    /// says which (its regions marked for dragging and its window buttons).
    /// </summary>
    public Func<int, int, int>? HitTest { get; set; }

    // ---- Like a WPF window, so the browser's code reads the same ----

    private string _title = "Vireo";
    public string Title { get => _title; set { _title = value; if (Handle != IntPtr.Zero) SetWindowText(Handle, value); } }
    public double MinWidth { get; set; } = 560;
    public double MinHeight { get; set; } = 380;
    public bool ShowActivated { get; set; } = true;
    public bool ShowInTaskbar { get; set; } = true;
    public bool IsVisible => Handle != IntPtr.Zero && IsWindowVisible(Handle) && !_hiddenByCloak;
    public bool IsActive { get; private set; }
    public bool IsLoaded => Handle != IntPtr.Zero;
    public bool IsClosed => _closed;

    private bool _topmost;
    public bool Topmost
    {
        get => _topmost;
        set { _topmost = value; if (Handle != IntPtr.Zero) SetWindowPos(Handle, value ? new IntPtr(-1) : new IntPtr(-2), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE); }
    }

    public event EventHandler? SourceInitialized, Loaded, Activated, Deactivated, StateChanged, LocationChanged, Closed, IsVisibleChanged;
    /// <summary>About to be minimized (before Windows hides it, and the windows it owns with it).</summary>
    public event EventHandler? Minimizing;
    public event EventHandler<CancelEventArgs>? Closing;

    /// <summary>The window is asked to close; setting Cancel keeps it (a subclass's say comes first, then <see cref="Closing"/>).</summary>
    protected virtual void OnClosing(CancelEventArgs e) => Closing?.Invoke(this, e);
    /// <summary>The window's size changed (its inside, in device-independent units).</summary>
    public event EventHandler? SizeChanged;
    /// <summary>The person moved or sized the window (not Windows or Vireo).</summary>
    public event EventHandler? MovedByHand;
    /// <summary>A screen came, went or changed (Windows then moves windows by itself).</summary>
    public event EventHandler? ScreensChanged;
    /// <summary>The window moved to a monitor with other scaling.</summary>
    public event EventHandler? DpiChanged;

    /// <summary>The window's place and size on the screen, in device-independent units of its monitor.</summary>
    public double Left { get => Bounds.Left / Scale; set => Move(value, null, null, null); }
    public double Top { get => Bounds.Top / Scale; set => Move(null, value, null, null); }
    public double Width { get => Bounds.Width / Scale; set => Move(null, null, value, null); }
    public double Height { get => Bounds.Height / Scale; set => Move(null, null, null, value); }
    /// <summary>The window's inside (where its visuals show), in device-independent units.</summary>
    public double ActualWidth => ClientPixels.Width / Scale;
    public double ActualHeight => ClientPixels.Height / Scale;

    private RECT _pendingBounds = new(100, 80, 100 + 1280, 80 + 820);
    private bool _boundsInPixels;

    /// <summary>The window's rectangle on the screen, in pixels.</summary>
    public RECT Bounds
    {
        get
        {
            if (Handle == IntPtr.Zero) return _boundsInPixels ? _pendingBounds : new RECT(_pendingBounds.Left, _pendingBounds.Top, _pendingBounds.Left + _pendingBounds.Width, _pendingBounds.Top + _pendingBounds.Height);
            GetWindowRect(Handle, out var r);
            return r;
        }
    }

    public RECT ClientPixels
    {
        get
        {
            if (Handle == IntPtr.Zero) return new RECT(0, 0, (int)(_pendingBounds.Width * Scale), (int)(_pendingBounds.Height * Scale));
            GetClientRect(Handle, out var r);
            return r;
        }
    }

    private void Move(double? left, double? top, double? width, double? height)
    {
        var s = Scale;
        if (Handle == IntPtr.Zero)
        {
            // Before the window exists: kept in device-independent units of the main monitor, applied when it is made.
            var b = _pendingBounds;
            var l = left ?? b.Left; var t = top ?? b.Top; var w = width ?? b.Width; var h = height ?? b.Height;
            _pendingBounds = new RECT((int)l, (int)t, (int)(l + w), (int)(t + h));
            _boundsInPixels = false;
            return;
        }
        var r = Bounds;
        int x = left is { } lv ? (int)Math.Round(lv * s) : r.Left, y = top is { } tv ? (int)Math.Round(tv * s) : r.Top;
        int cx = width is { } wv ? (int)Math.Round(wv * s) : r.Width, cy = height is { } hv ? (int)Math.Round(hv * s) : r.Height;
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        SetWindowPos(Handle, IntPtr.Zero, x, y, cx, cy, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>Places the window by pixels on the screen (as remembered between runs, on whichever monitor it was).</summary>
    public void SetBoundsPixels(RECT r)
    {
        if (Handle == IntPtr.Zero) { _pendingBounds = r; _boundsInPixels = true; return; }
        SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>The window's place and size when it is neither maximized nor minimized (pixels on the screen).</summary>
    public RECT RestoreBoundsPixels
    {
        get
        {
            if (Handle == IntPtr.Zero) return _pendingBounds;
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            GetWindowPlacement(Handle, ref wp);
            // The placement is in workspace coordinates: the same as the screen's unless a taskbar sits at the top or left.
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST), ref info);
            var dx = info.rcWork.Left - info.rcMonitor.Left; var dy = info.rcWork.Top - info.rcMonitor.Top;
            var n = wp.rcNormalPosition;
            return new RECT(n.Left + dx, n.Top + dy, n.Right + dx, n.Bottom + dy);
        }
    }

    public Rect RestoreBounds { get { var r = RestoreBoundsPixels; var s = Scale; return new Rect(r.Left / s, r.Top / s, r.Width / s, r.Height / s); } }

    private WindowState _wantedState = WindowState.Normal;
    public WindowState WindowState
    {
        get
        {
            if (Handle == IntPtr.Zero) return _wantedState;
            return IsIconic(Handle) ? WindowState.Minimized : IsZoomed(Handle) ? WindowState.Maximized : WindowState.Normal;
        }
        set
        {
            _wantedState = value;
            if (Handle == IntPtr.Zero || !IsWindowVisible(Handle)) return;
            if (value == WindowState.Minimized) Minimizing?.Invoke(this, EventArgs.Empty);
            ShowWindow(Handle, value switch { WindowState.Maximized => SW_SHOWMAXIMIZED, WindowState.Minimized => SW_MINIMIZE, _ => SW_RESTORE });
        }
    }

    // ---- Making it, showing it, closing it ----

    /// <summary>Makes the window (hidden), with its visual tree; <see cref="Show"/> puts it on the screen.</summary>
    public void EnsureHandle()
    {
        if (Handle != IntPtr.Zero) return;
        Register();
        var ex = WS_EX_NOREDIRECTIONBITMAP | (ShowInTaskbar ? 0 : WS_EX_TOOLWINDOW) | (_topmost ? WS_EX_TOPMOST : 0);
        var (x, y, w, h) = (_pendingBounds.Left, _pendingBounds.Top, _pendingBounds.Width, _pendingBounds.Height);
        if (!_boundsInPixels)
        {
            // Units of the monitor it lands on: made at 96 first, then scaled once its monitor is known.
            var monitor = MonitorFromPoint(new POINT(x, y), MONITOR_DEFAULTTONEAREST);
            var dpi = MonitorDpi(monitor);
            var s = dpi / 96.0;
            (x, y, w, h) = ((int)(x * s), (int)(y * s), (int)(w * s), (int)(h * s));
        }
        Handle = CreateWindowEx(ex, ClassName, _title, WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN, x, y, w, h, IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        if (Handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        s_surfaces[Handle] = this;
        _dpi = GetDpiForWindow(Handle);
        // The frame's first measuring (WM_NCCALCSIZE) came during CreateWindowEx, before this window could answer it: once more,
        // now, so the inside is the whole window from the start (no Windows title bar, ever).
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_NOOWNERZORDER);
        _target = Composition.CreateTarget(Handle);
        _target.Root = Root;
        ApplyFrame();
        ApplyIcon();
        Input.Attach();
        SourceInitialized?.Invoke(this, EventArgs.Empty);
    }

    private static uint MonitorDpi(IntPtr monitor) => GetDpiForMonitor(monitor, 0, out var dx, out _) == 0 ? dx : 96;
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    private bool _hiddenByCloak;

    /// <summary>
    /// Puts the window on the screen. Until <see cref="Reveal"/> (Vireo's interface has drawn), Windows keeps it invisible,
    /// so the window never appears empty; it shows on its own after a moment if that takes long.
    /// </summary>
    public void Show()
    {
        EnsureHandle();
        if (!_revealed) { Cloak(true); _ = RevealSoon(); }
        var cmd = _wantedState switch
        {
            WindowState.Maximized => SW_SHOWMAXIMIZED,
            WindowState.Minimized => ShowActivated ? SW_SHOWMINIMIZED : SW_SHOWMINNOACTIVE,
            _ => ShowActivated ? SW_SHOW : SW_SHOWNA,
        };
        var was = IsVisible;
        ShowWindow(Handle, cmd);
        if (ShowActivated && _wantedState != WindowState.Minimized) SetForegroundWindow(Handle);
        if (!_loaded) { _loaded = true; Loaded?.Invoke(this, EventArgs.Empty); }
        if (was != IsVisible) IsVisibleChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool _loaded;

    private async Task RevealSoon()
    {
        await Task.Delay(1500);
        if (!_revealed) Reveal();
    }

    /// <summary>The window's content is drawn: it shows (see <see cref="Show"/>).</summary>
    public void Reveal()
    {
        if (_revealed || Handle == IntPtr.Zero) return;
        _revealed = true;
        Cloak(false);
        if (_fadeMs > 0)
        {
            // A calm fade in (the compositor's own: the window's thread being busy does not make it stutter).
            var a = Compositor.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(0, 0);
            a.InsertKeyFrame(1, 1, Compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.33f, 1f), new System.Numerics.Vector2(0.68f, 1f)));
            a.Duration = TimeSpan.FromMilliseconds(_fadeMs);
            Root.StartAnimation("Opacity", a);
            _fadeMs = 0;
        }
        IsVisibleChanged?.Invoke(this, EventArgs.Empty);
    }

    private double _fadeMs;

    /// <summary>The window fades in when it first shows (over <paramref name="ms"/>).</summary>
    public void FadeInOnShow(double ms) => _fadeMs = ms;

    private void Cloak(bool on)
    {
        var v = on ? 1 : 0;
        _hiddenByCloak = on;
        try { _ = DwmSetWindowAttribute(Handle, DWMWA_CLOAK, ref v, sizeof(int)); } catch { /* shown as it is */ }
    }

    public void Hide()
    {
        if (Handle == IntPtr.Zero || !IsWindowVisible(Handle)) return;
        ShowWindow(Handle, SW_HIDE);
        IsVisibleChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Activate()
    {
        if (Handle == IntPtr.Zero) return false;
        if (IsIconic(Handle)) ShowWindow(Handle, SW_RESTORE);
        return SetForegroundWindow(Handle);
    }

    /// <summary>Asks the window to close (<see cref="Closing"/> may keep it).</summary>
    public void Close()
    {
        if (Handle == IntPtr.Zero) { if (!_closed) { _closed = true; Closed?.Invoke(this, EventArgs.Empty); } return; }
        PostMessage(Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Closes it now, as <see cref="Close"/> does but before returning.</summary>
    public void CloseNow()
    {
        if (Handle != IntPtr.Zero) SendMessage(Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    // ---- The icon (taskbar, Alt+Tab) ----

    private System.Windows.Media.ImageSource? _icon;
    private IntPtr _bigIcon, _smallIconHandle;

    /// <summary>The window's own icon (an app window's, the grey look's mark); null: Vireo's.</summary>
    public System.Windows.Media.ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; ApplyIcon(); }
    }

    public void SetIcon(string path)
    {
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(path), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad); }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException or UriFormatException) { /* Vireo's own */ }
    }

    private void ApplyIcon()
    {
        if (Handle == IntPtr.Zero || _icon is null) return;
        var big = IconHandle.From(_icon, GetSystemMetricsForDpi(11 /* SM_CXICON */, _dpi));
        var small = IconHandle.From(_icon, GetSystemMetricsForDpi(49 /* SM_CXSMICON */, _dpi));
        if (big != IntPtr.Zero) SendMessage(Handle, 0x0080 /* WM_SETICON */, (IntPtr)1, big);
        if (small != IntPtr.Zero) SendMessage(Handle, 0x0080, IntPtr.Zero, small);
        IconHandle.Destroy(_bigIcon);
        IconHandle.Destroy(_smallIconHandle);
        (_bigIcon, _smallIconHandle) = (big, small);
    }

    // ---- The frame ----

    private bool _dark = true;
    private int _backdrop; // 0: Vireo's own colour; 2 Mica, 3 Acrylic, 4 Mica Alt

    /// <summary>Windows' frame in the dark or light look (its border, the shadow's tone, the system menu).</summary>
    public bool DarkFrame { get => _dark; set { _dark = value; ApplyFrame(); } }

    /// <summary>
    /// The material Windows draws behind the window (Windows 11): 2 Mica, 3 Acrylic, 4 Mica Alt; 0 for none (the window's
    /// own colour, <see cref="Backdrop"/>). Where Windows cannot draw it, the window's own colour shows.
    /// </summary>
    public int Material { get => _backdrop; set { _backdrop = value; ApplyFrame(); } }

    public static bool CanUseMaterial => Environment.OSVersion.Version.Build >= 22621;

    private void ApplyFrame()
    {
        if (Handle == IntPtr.Zero) return;
        var dark = _dark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var round = _fullscreen ? 1 : 2; // DWMWCP_DONOTROUND in full screen, else DWMWCP_ROUND
        _ = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        CornersForTest = round;
        var material = CanUseMaterial ? _backdrop : 0;
        // A material shows through the inside only where the window's frame is extended over it (all of it).
        var margins = material > 0 ? new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new MARGINS();
        _ = DwmExtendFrameIntoClientArea(Handle, ref margins);
        // With the frame over the inside, Windows draws its own minimize, maximize and close there, showing through the
        // see-through bar under Vireo's (they looked doubled on Mica). It draws them only for a window with a system menu
        // style: on a material that style is left off (Vireo shows the system menu itself, and its own buttons).
        var style = (uint)GetWindowLong(Handle, GWL_STYLE).ToInt64();
        var wanted = material > 0 ? style & ~WS_SYSMENU : style | WS_SYSMENU;
        if (wanted != style) SetWindowLong(Handle, GWL_STYLE, (IntPtr)wanted);
        if (CanUseMaterial) _ = DwmSetWindowAttribute(Handle, DWMWA_SYSTEMBACKDROP_TYPE, ref material, sizeof(int));
        Backdrop.Opacity = material > 0 ? 0 : 1;
    }

    /// <summary>The colour behind everything (the window's own colour).</summary>
    public void SetBackground(System.Windows.Media.Color color) => Backdrop.Brush = Compositor.CreateColorBrush(Composition.Color(color));

    /// <summary>Windows' invisible resize border beside the window, in pixels (it reaches over the screen's edge when maximized).</summary>
    public (int X, int Y) ResizeFrame()
    {
        var pad = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, _dpi);
        return (GetSystemMetricsForDpi(SM_CXSIZEFRAME, _dpi) + pad, GetSystemMetricsForDpi(SM_CYSIZEFRAME, _dpi) + pad);
    }

    // ---- Full screen ----

    private bool _fullscreen;
    private WINDOWPLACEMENT _beforeFullscreen;

    /// <summary>For the self-test: the corner and outline Vireo last asked Windows for (1 square, 2 round; outline
    /// 0xFFFFFFFE none, 0xFFFFFFFF Windows' own).</summary>
    public int CornersForTest { get; private set; } = 2;
    /// <summary>For the self-test: whether Windows may draw its own minimize, maximize and close (the system menu style).</summary>
    public bool SystemButtonsForTest => Handle != IntPtr.Zero && ((uint)GetWindowLong(Handle, GWL_STYLE).ToInt64() & WS_SYSMENU) != 0;
    public int OutlineForTest { get; private set; } = unchecked((int)0xFFFFFFFF);

    /// <summary>The window covers its whole monitor, with no frame (a video, a game, F11).</summary>
    public bool Fullscreen
    {
        get => _fullscreen;
        set
        {
            if (value == _fullscreen || Handle == IntPtr.Zero) return;
            _fullscreen = value;
            var style = (uint)GetWindowLong(Handle, GWL_STYLE).ToInt64();
            if (value)
            {
                _beforeFullscreen = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                GetWindowPlacement(Handle, ref _beforeFullscreen);
                SetWindowLong(Handle, GWL_STYLE, (IntPtr)(style & ~(WS_CAPTION | WS_THICKFRAME)));
                // Real full screen: square corners and no outline (Windows 11 draws both on every window otherwise).
                var square = 1; // DWMWCP_DONOTROUND
                _ = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref square, sizeof(int));
                CornersForTest = square;
                var none = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
                _ = DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref none, sizeof(int));
                OutlineForTest = none;
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                GetMonitorInfo(MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST), ref info);
                var m = info.rcMonitor;
                SetWindowPos(Handle, IntPtr.Zero, m.Left, m.Top, m.Width, m.Height, SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOOWNERZORDER);
            }
            else
            {
                SetWindowLong(Handle, GWL_STYLE, (IntPtr)(style | WS_CAPTION | WS_THICKFRAME));
                var outline = unchecked((int)0xFFFFFFFF); // DWMWA_COLOR_DEFAULT
                _ = DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref outline, sizeof(int));
                OutlineForTest = outline;
                ApplyFrame(); // rounded again
                SetWindowPlacement(Handle, ref _beforeFullscreen);
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOOWNERZORDER);
            }
        }
    }

    // ---- Messages ----

    private static void Register()
    {
        if (s_registered) return;
        try { ExtractIconEx(Environment.ProcessPath ?? "", 0, out s_icon, out s_smallIcon, 1); } catch { /* Windows' default icon */ }
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            style = 0x0008, // CS_DBLCLKS: double clicks arrive as such (pages are told about them)
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_proc),
            hInstance = GetModuleHandle(null),
            hIcon = s_icon,
            hIconSm = s_smallIcon,
            lpszClassName = ClassName,
        };
        if (RegisterClassEx(ref wc) == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        s_registered = true;
    }

    private static IntPtr StaticProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        if (!s_surfaces.TryGetValue(hwnd, out var surface)) return DefWindowProc(hwnd, msg, wParam, lParam);
        try
        {
            var handled = false;
            var result = surface.Proc(msg, wParam, lParam, ref handled);
            return handled ? result : DefWindowProc(hwnd, msg, wParam, lParam);
        }
        catch (Exception e)
        {
            App.Log($"Window message 0x{msg:X}", e);
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }
    }

    /// <summary>A window's own handling of a message before Vireo's (return a result and set handled to answer it).</summary>
    public Func<int, IntPtr, IntPtr, (bool Handled, IntPtr Result)>? Hook { get; set; }

    private IntPtr Proc(int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (Hook?.Invoke(msg, wParam, lParam) is (true, var hooked)) { handled = true; return hooked; }
        switch (msg)
        {
            case WM_NCCALCSIZE:
                if (wParam == IntPtr.Zero) break;
                FitClientArea(lParam);
                handled = true;
                return IntPtr.Zero;

            case WM_NCHITTEST:
            {
                handled = true;
                return (IntPtr)HitTestAt(lParam);
            }

            case WM_NCACTIVATE:
                // No frame of Windows' own to repaint (its caption is gone): only the activation itself.
                handled = true;
                return DefWindowProc(Handle, msg, wParam, new IntPtr(-1));

            case WM_NCPAINT:
                if (_fullscreen) { handled = true; return IntPtr.Zero; }
                break;

            case WM_ERASEBKGND:
                handled = true;
                return new IntPtr(1);

            case WM_PAINT:
                ValidateRect(Handle, IntPtr.Zero);
                handled = true;
                return IntPtr.Zero;

            case WM_GETMINMAXINFO:
            {
                var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                info.ptMinTrackSize = new POINT((int)(MinWidth * Scale), (int)(MinHeight * Scale));
                Marshal.StructureToPtr(info, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            case WM_DPICHANGED:
            {
                _dpi = (uint)LoWord(wParam);
                var r = Marshal.PtrToStructure<RECT>(lParam);
                SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE);
                DpiChanged?.Invoke(this, EventArgs.Empty);
                handled = true;
                return IntPtr.Zero;
            }

            case WM_SIZE:
            {
                var state = WindowState;
                SizeChanged?.Invoke(this, EventArgs.Empty);
                if (state != _lastState) { _lastState = state; StateChanged?.Invoke(this, EventArgs.Empty); }
                break;
            }

            case WM_MOVE:
                LocationChanged?.Invoke(this, EventArgs.Empty);
                break;

            case 0x007E: // WM_DISPLAYCHANGE: a screen came, went or changed
                ScreensChanged?.Invoke(this, EventArgs.Empty);
                break;

            case WM_EXITSIZEMOVE: // the person let go of the window after moving or sizing it
                MovedByHand?.Invoke(this, EventArgs.Empty);
                break;

            case WM_ACTIVATE:
            {
                var active = LoWord(wParam) != 0;
                if (active != IsActive)
                {
                    IsActive = active;
                    (active ? Activated : Deactivated)?.Invoke(this, EventArgs.Empty);
                }
                if (active) Input.RestoreFocus();
                break;
            }

            case WM_SETFOCUS:
                Input.RestoreFocus();
                handled = true;
                return IntPtr.Zero;

            case WM_SHOWWINDOW:
                break;

            // Minimize from Windows (the button, the taskbar, Win+Down): said before Windows hides the window and what it owns.
            case WM_SYSCOMMAND when ((long)wParam & 0xFFF0) == 0xF020 /* SC_MINIMIZE */:
                Minimizing?.Invoke(this, EventArgs.Empty);
                break;

            // Windows is ending the session (shutting down, signing out) or an installer is closing Vireo through the Restart
            // Manager: everything is saved at the first message, and Vireo ends properly at the second. Left to the default
            // answer, Vireo said yes and went on running until it was ended by force: nothing saved at the last moment, and
            // the next start said it had crashed.
            case 0x0011: // WM_QUERYENDSESSION
                handled = true;
                SessionEndingAsked?.Invoke();
                return (IntPtr)1;
            case 0x0016 when wParam != IntPtr.Zero: // WM_ENDSESSION, and it does end
                handled = true;
                SessionEnded?.Invoke();
                return IntPtr.Zero;

            case WM_CLOSE:
            {
                handled = true;
                if (_closing) return IntPtr.Zero;
                var e = new CancelEventArgs();
                OnClosing(e);
                if (e.Cancel) return IntPtr.Zero;
                _closing = true;
                DestroyWindow(Handle);
                return IntPtr.Zero;
            }

            case WM_DESTROY:
                Input.Detach();
                if (_target is not null) { _target.Root = null; _target.Dispose(); _target = null; }
                s_surfaces.Remove(Handle);
                _closed = true;
                Closed?.Invoke(this, EventArgs.Empty);
                Handle = IntPtr.Zero;
                if (s_surfaces.Count == 0) AllClosed?.Invoke();
                break;

            // A click on Vireo's close button of a window behind: it closes at once, the click is not spent on bringing the
            // window forward first (and nothing comes forward only to go).
            case WM_MOUSEACTIVATE when HiWord(lParam) is WM_LBUTTONDOWN or WM_NCLBUTTONDOWN && LoWord(lParam) == HTCLOSE:
                handled = true;
                return new IntPtr(3); // MA_NOACTIVATE

            // Vireo's own minimize, maximize and close (in its interface, where Windows is told they are: snap layouts).
            case WM_NCLBUTTONDOWN:
            case WM_NCLBUTTONDBLCLK:
            {
                var hit = wParam.ToInt32();
                if (hit is HTMINBUTTON or HTMAXBUTTON or HTCLOSE)
                {
                    _pressedButton = hit;
                    Input.CaptionButton(lParam, InputRouter.CaptionEvent.Down);
                    handled = true;
                    return IntPtr.Zero;
                }
                break;
            }
            case WM_NCLBUTTONUP:
            {
                var hit = wParam.ToInt32();
                if (hit is HTMINBUTTON or HTMAXBUTTON or HTCLOSE)
                {
                    Input.CaptionButton(lParam, InputRouter.CaptionEvent.Up);
                    var pressed = _pressedButton;
                    _pressedButton = 0;
                    if (pressed == hit)
                    {
                        if (hit == HTMINBUTTON) WindowState = WindowState.Minimized;
                        else if (hit == HTMAXBUTTON) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                        else Close();
                    }
                    handled = true;
                    return IntPtr.Zero;
                }
                break;
            }
            case WM_NCMOUSEMOVE:
            {
                var hit = wParam.ToInt32();
                if (hit is HTMINBUTTON or HTMAXBUTTON or HTCLOSE or HTCAPTION)
                {
                    TrackLeave(nonClient: true);
                    Input.CaptionButton(lParam, InputRouter.CaptionEvent.Move);
                }
                break;
            }
            case WM_NCMOUSELEAVE:
                _trackingNcLeave = false;
                // Still held down (the window was brought forward between press and release): the press stands.
                if ((GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) == 0) _pressedButton = 0;
                Input.CaptionButton(IntPtr.Zero, InputRouter.CaptionEvent.Leave);
                break;
            case WM_NCRBUTTONUP:
                if (wParam.ToInt32() == HTCAPTION) { ShowSystemMenu(LoWord(lParam), HiWord(lParam)); handled = true; return IntPtr.Zero; }
                break;

            case WM_SETCURSOR:
                if (LoWord(lParam) == HTCLIENT && Input.SetCursor()) { handled = true; return new IntPtr(1); }
                break;

            case WM_MOUSEMOVE:
                TrackLeave(nonClient: false);
                goto case WM_LBUTTONDOWN;
            case WM_LBUTTONDOWN: case WM_LBUTTONUP: case WM_LBUTTONDBLCLK:
            case WM_RBUTTONDOWN: case WM_RBUTTONUP: case WM_RBUTTONDBLCLK:
            case WM_MBUTTONDOWN: case WM_MBUTTONUP: case WM_MBUTTONDBLCLK:
            case WM_XBUTTONDOWN: case WM_XBUTTONUP: case WM_XBUTTONDBLCLK:
            case WM_MOUSEWHEEL: case WM_MOUSEHWHEEL:
                if (Input.Mouse(msg, wParam, lParam)) { handled = true; return msg is WM_XBUTTONDOWN or WM_XBUTTONUP or WM_XBUTTONDBLCLK ? new IntPtr(1) : IntPtr.Zero; }
                break;
            case WM_MOUSELEAVE:
                _trackingLeave = false;
                Input.MouseLeft();
                handled = true;
                return IntPtr.Zero;
            case WM_CAPTURECHANGED:
                Input.CaptureLost(lParam);
                break;

            case WM_POINTERDOWN: case WM_POINTERUP: case WM_POINTERUPDATE: case WM_POINTERENTER: case WM_POINTERLEAVE:
            case WM_POINTERCAPTURECHANGED: case WM_POINTERACTIVATE:
                if (Input.Pointer(msg, wParam, lParam, out var pointerResult)) { handled = true; return pointerResult; }
                break;

            case WM_GETOBJECT:
                if (Input.Accessibility(wParam, lParam) is { } provider) { handled = true; return provider; }
                break;
        }
        return IntPtr.Zero;
    }

    private int _pressedButton;

    private void TrackLeave(bool nonClient)
    {
        if (nonClient ? _trackingNcLeave : _trackingLeave) return;
        var e = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE | (nonClient ? TME_NONCLIENT : 0), hwndTrack = Handle };
        if (TrackMouseEvent(ref e)) { if (nonClient) _trackingNcLeave = true; else _trackingLeave = true; }
    }

    /// <summary>
    /// WM_NCCALCSIZE: the window's inside is all of it but Windows' own resize border at the left, right and bottom (invisible,
    /// as in other browsers: it can be grabbed just outside the window's edge). The top is Vireo's: its tabs reach it. A
    /// maximized window's border falls off the screen, so it is taken off at the top too; full screen has no border at all.
    /// </summary>
    private void FitClientArea(IntPtr lParam)
    {
        if (_fullscreen) return;
        var p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(lParam);
        var r = p.r0;
        var (x, y) = ResizeFrame();
        if (IsZoomed(Handle))
        {
            r.Left += x; r.Right -= x; r.Top += y; r.Bottom -= y;
            // A taskbar that hides itself must still be reachable: one pixel is left free along its edge.
            var edge = AutoHideTaskbarEdge();
            if (edge == 1) r.Top += 1; else if (edge == 3) r.Bottom -= 1; else if (edge == 0) r.Left += 1; else if (edge == 2) r.Right -= 1;
        }
        else { r.Left += x; r.Right -= x; r.Bottom -= y; }
        if (r.Right < r.Left) r.Right = r.Left;
        if (r.Bottom < r.Top) r.Bottom = r.Top;
        p.r0 = r;
        Marshal.StructureToPtr(p, lParam, false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

    /// <summary>The edge (0 left, 1 top, 2 right, 3 bottom) of the window's monitor with a taskbar that hides itself; -1 for none.</summary>
    private int AutoHideTaskbarEdge()
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST), ref info)) return -1;
        for (uint edge = 0; edge < 4; edge++)
        {
            var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), uEdge = edge, rc = info.rcMonitor };
            if (SHAppBarMessage(0x0000000b /* ABM_GETAUTOHIDEBAREX */, ref data) != IntPtr.Zero) return (int)edge;
        }
        return -1;
    }

    private int HitTestAt(IntPtr lParam)
    {
        int sx = LoWord(lParam), sy = HiWord(lParam);
        if (!GetWindowRect(Handle, out var w)) return HTNOWHERE;
        if (_fullscreen) return HTCLIENT;
        var (fx, fy) = ResizeFrame();
        var normal = !IsZoomed(Handle);
        if (normal)
        {
            // Windows' border beside the window (outside its inside) and the band along its top (inside: the tabs reach it).
            bool left = sx < w.Left + fx, right = sx >= w.Right - fx, bottom = sy >= w.Bottom - fy, top = sy < w.Top + fy;
            // The corners are generous (a border's width along the side), as Windows' own are.
            bool lowCorner = sy >= w.Bottom - 2 * fy, highCorner = sy < w.Top + 2 * fy;
            if (top) return sx < w.Left + 2 * fx ? HTTOPLEFT : sx >= w.Right - 2 * fx ? HTTOPRIGHT : HTTOP;
            if (bottom || (lowCorner && (left || right))) return left ? HTBOTTOMLEFT : right ? HTBOTTOMRIGHT : HTBOTTOM;
            if (left) return highCorner ? HTTOPLEFT : HTLEFT;
            if (right) return highCorner ? HTTOPRIGHT : HTRIGHT;
        }
        var p = new POINT(sx, sy);
        ScreenToClient(Handle, ref p);
        return HitTest?.Invoke(p.X, p.Y) ?? HTCLIENT;
    }

    private void ShowSystemMenu(int x, int y)
    {
        var menu = GetSystemMenu(Handle, false);
        if (menu == IntPtr.Zero) return;
        var max = IsZoomed(Handle);
        const uint Enabled = 0, Grayed = 1;
        EnableMenuItem(menu, 0xF120 /* SC_RESTORE */, max ? Enabled : Grayed);
        EnableMenuItem(menu, 0xF010 /* SC_MOVE */, max ? Grayed : Enabled);
        EnableMenuItem(menu, 0xF000 /* SC_SIZE */, max ? Grayed : Enabled);
        EnableMenuItem(menu, 0xF030 /* SC_MAXIMIZE */, max ? Grayed : Enabled);
        EnableMenuItem(menu, 0xF020 /* SC_MINIMIZE */, Enabled);
        var cmd = TrackPopupMenu(menu, 0x0100 /* TPM_RETURNCMD */, x, y, 0, Handle, IntPtr.Zero);
        if (cmd != 0) PostMessage(Handle, WM_SYSCOMMAND, (IntPtr)cmd, IntPtr.Zero);
    }

    /// <summary>The surface for a window handle of Vireo's, if it is one.</summary>
    /// <summary>The last of Vireo's windows closed (after its own Closed handlers ran).</summary>
    public static event Action? AllClosed;
    /// <summary>Windows asks whether the session may end (or an installer asks Vireo to close): save now.</summary>
    public static event Action? SessionEndingAsked;
    /// <summary>The session ends (or the installer closes Vireo): end now, properly.</summary>
    public static event Action? SessionEnded;

    /// <summary>How many of Vireo's windows are open.</summary>
    public static int OpenCount => s_surfaces.Count;

    public static Surface? From(IntPtr hwnd) => s_surfaces.TryGetValue(hwnd, out var s) ? s : null;
}
