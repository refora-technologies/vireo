using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Spectra.Services;

namespace Spectra.Controls;

/// <summary>
/// The window's grip while its top bar is folded away (app windows, and normal windows with "Hide the top bar"): a slim
/// invisible strip along the top edge that drags the window, and a small see-through pill of caption buttons (minimize,
/// maximize, close) floating over the page's top right corner.
/// <para>
/// The page is a window of its own (WebView2) that WPF cannot draw over, so this is a small see-through window owned by the
/// browser window and kept over its top edge. It follows every move, resize, maximize and change of screen or scaling, and is
/// hidden with the window (minimized, hidden to the tray or mini mode, full screen) and while the full bar is showing.
/// </para>
/// <para>
/// Everything a title bar does still comes from Windows itself: a press on the strip or on the pill's empty space starts
/// Windows' own move (Aero Snap, dragging a maximized window down), a double-click maximizes or restores, a right-click opens
/// the window's system menu. Over the maximize button this window steps aside (HTTRANSPARENT) and the browser window answers
/// "maximize button" for that spot, so Windows 11's snap layouts open from it as from any window's.
/// </para>
/// </summary>
internal sealed class CaptionOverlay : Window
{
    internal const double StripHeight = 8;      // the invisible drag strip along the top edge
    internal const double PillTop = 6, PillRight = 6, PillHeight = 30, ButtonWidth = 40;
    private const double IdleOpacity = 0.4;     // quiet while the page is in use; fully there under the pointer
    private const double OverlayHeight = PillTop + PillHeight + 2;

    private readonly Window _owner;
    private readonly Action _toggleMaximize;
    private readonly Grid _root;
    private readonly Border _pill;
    private readonly Button _min, _max, _close;
    private double _shown = 1; // 1 - the bar's reveal: the pill gives way as the full bar comes down
    private bool _hot;
    private IntPtr _hwnd;

    /// <summary>The pointer is over the pill (it is fully visible and the page under its maximize button is cut away).</summary>
    internal bool Hot => _hot;
    internal event Action<bool>? HotChanged;

    internal CaptionOverlay(Window owner, Action toggleMaximize)
    {
        _owner = owner;
        _toggleMaximize = toggleMaximize;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        Title = "";
        SizeToContent = SizeToContent.Manual;
        Width = 400;
        Height = OverlayHeight;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        _root = new Grid();
        // The strip: drawn at 1/255, invisible, yet it takes the mouse (a fully clear pixel of a see-through window does not).
        var strip = new Border { Height = StripHeight, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        Grip(strip);
        _root.Children.Add(strip);

        var light = App.LightLook;
        var glass = Res("BgColor", light ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x1C, 0x1C, 0x1C));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _min = Caption("", "Minimize", close: false);
        _max = Caption(Glyph.Maximize, "Maximize", close: false);
        _close = Caption("", "Close", close: true);
        _min.Click += (_, _) => _owner.WindowState = WindowState.Minimized;
        _max.Click += (_, _) => _toggleMaximize(); // (only by keyboard or test: the pointer's clicks go to the window, for snap layouts)
        _close.Click += (_, _) => _owner.Close();
        buttons.Children.Add(_min);
        buttons.Children.Add(_max);
        buttons.Children.Add(_close);
        _pill = new Border
        {
            Height = PillHeight,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, PillTop, PillRight, 0),
            // A few pixels of empty glass before the buttons: somewhere on the pill to grab the window by.
            Padding = new Thickness(8, 0, 0, 0),
            CornerRadius = new CornerRadius(PillHeight / 2),
            Background = new SolidColorBrush(glass), // opaque: the cut under the maximize button never shows through the lit pill
            BorderBrush = new SolidColorBrush(Res("Line2Color", light ? Color.FromArgb(0x26, 0, 0, 0) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF))),
            BorderThickness = new Thickness(1),
            Child = buttons,
            Opacity = IdleOpacity,
            ClipToBounds = false,
        };
        Grip(_pill);
        _root.Children.Add(_pill);
        Content = _root;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            const int ExStyle = -20, NoActivate = 0x08000000, ToolWindow = 0x80;
            SetWindowLongPtr(_hwnd, ExStyle, new IntPtr(GetWindowLongPtr(_hwnd, ExStyle).ToInt64() | NoActivate | ToolWindow));
            HwndSource.FromHwnd(_hwnd)?.AddHook(Hook);
        };
        _pill.MouseEnter += (_, _) => SetHot(true);
    }


    private static Color Res(string key, Color fallback) => Application.Current.TryFindResource(key) is Color c ? c : fallback;

    /// <summary>A caption button: Windows' own glyphs, a soft fill on hover, Windows' red for close.</summary>
    private Button Caption(string glyph, string name, bool close)
    {
        var light = App.LightLook;
        var ink = new SolidColorBrush(Res("TextColor", light ? Colors.Black : Colors.White));
        var hover = close ? Color.FromRgb(0xC4, 0x2B, 0x1C) : (light ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        var bg = new SolidColorBrush(Colors.Transparent);
        var b = new Button
        {
            Width = ButtonWidth,
            Height = PillHeight - 2,
            Content = glyph,
            FontFamily = (FontFamily)Application.Current.FindResource("CaptionIcons"),
            FontSize = 10,
            Focusable = false,
            Foreground = ink,
            Background = bg,
            ToolTip = null,
        };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, close ? new CornerRadius(0, PillHeight / 2 - 1, PillHeight / 2 - 1, 0) : new CornerRadius(0));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        b.Template = template;
        bool? lit = null;
        void Light(bool on)
        {
            if (lit == on) return;
            lit = on;
            var to = on ? hover : Color.FromArgb(0, hover.R, hover.G, hover.B);
            var ms = Motion.Reduced ? 0 : on ? 120 : 180;
            bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            if (close) b.Foreground = on ? Brushes.White : ink;
        }
        _light[b] = Light;
        // The maximize button never sees the pointer itself (the window answers for it, for snap layouts): it is lit from there.
        b.MouseEnter += (_, _) => { if (b != _max) LightOnly(b); };
        b.MouseLeave += (_, _) => { if (b != _max) Light(false); };
        return b;
    }

    private readonly Dictionary<Button, Action<bool>> _light = [];

    /// <summary>One button lit at a time (the pointer can leave one for the maximize button without this window hearing of it).</summary>
    private void LightOnly(Button? b)
    {
        foreach (var (button, light) in _light) light(button == b);
    }

    /// <summary>The strip and the pill's empty glass act as a title bar.</summary>
    private void Grip(FrameworkElement e)
    {
        e.MouseLeftButtonDown += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject d && IsInButton(d)) return;
            args.Handled = true;
            GetCursorPos(out var p);
            var now = Environment.TickCount64;
            if (now - _lastDown <= GetDoubleClickTime() && Math.Abs(p.X - _lastDownAt.X) <= 4 && Math.Abs(p.Y - _lastDownAt.Y) <= 4)
            {
                _lastDown = 0;
                _pressed = null;
                _toggleMaximize();
                return;
            }
            _lastDown = now;
            _lastDownAt = p;
            // The move starts once the pointer really moves (Windows' drag distance); a click alone stays a click, so a second
            // one can make a double-click.
            _pressed = e;
            e.CaptureMouse();
        };
        e.MouseMove += (_, _) =>
        {
            if (_pressed != e || !e.IsMouseCaptured) return;
            GetCursorPos(out var p);
            if (Math.Abs(p.X - _lastDownAt.X) < GetSystemMetrics(68 /* SM_CXDRAG */) && Math.Abs(p.Y - _lastDownAt.Y) < GetSystemMetrics(69 /* SM_CYDRAG */)) return;
            _pressed = null;
            _lastDown = 0;
            e.ReleaseMouseCapture();
            var owner = new WindowInteropHelper(_owner).Handle;
            if (owner == IntPtr.Zero) return;
            _owner.Activate();
            ReleaseCapture();
            // Windows' own move, as from a title bar: Aero Snap, and a maximized window comes down under the pointer.
            SendMessage(owner, 0x00A1 /* WM_NCLBUTTONDOWN */, new IntPtr(2) /* HTCAPTION */, MakeLParam(_lastDownAt.X, _lastDownAt.Y));
        };
        e.MouseLeftButtonUp += (_, _) =>
        {
            if (_pressed != e) return;
            _pressed = null;
            e.ReleaseMouseCapture();
            _owner.Activate(); // a click on the window's edge brings it forward, as a title bar does
        };
        e.MouseRightButtonUp += (_, args) =>
        {
            if (args.OriginalSource is DependencyObject d && IsInButton(d)) return;
            args.Handled = true;
            ShowSystemMenu();
        };
    }

    private static bool IsInButton(DependencyObject d)
    {
        for (var x = d; x is not null; x = x is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is Button) return true;
        return false;
    }

    /// <summary>The window's own menu (Restore, Move, Size, Minimize, Maximize, Close) at the pointer, as a right-click on a title bar gives.</summary>
    internal void ShowSystemMenu()
    {
        var owner = new WindowInteropHelper(_owner).Handle;
        if (owner == IntPtr.Zero) return;
        GetCursorPos(out var p);
        var menu = GetSystemMenu(owner, false);
        if (menu == IntPtr.Zero) return;
        // The menu's items follow the window's state (WindowChrome windows have no frame to keep them up to date).
        var max = _owner.WindowState == WindowState.Maximized;
        const uint Enabled = 0, Grayed = 1;
        EnableMenuItem(menu, 0xF120 /* SC_RESTORE */, max ? Enabled : Grayed);
        EnableMenuItem(menu, 0xF010 /* SC_MOVE */, max ? Grayed : Enabled);
        EnableMenuItem(menu, 0xF000 /* SC_SIZE */, max ? Grayed : Enabled);
        EnableMenuItem(menu, 0xF020 /* SC_MINIMIZE */, Enabled);
        EnableMenuItem(menu, 0xF030 /* SC_MAXIMIZE */, max ? Grayed : Enabled);
        EnableMenuItem(menu, 0xF060 /* SC_CLOSE */, Enabled);
        _owner.Activate();
        var command = TrackPopupMenuEx(menu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */, p.X, p.Y, owner, IntPtr.Zero);
        if (command != 0) PostMessage(owner, 0x0112 /* WM_SYSCOMMAND */, new IntPtr(command), IntPtr.Zero);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case 0x0021: // WM_MOUSEACTIVATE: a click here never takes the focus from the page
                handled = true;
                return new IntPtr(3); // MA_NOACTIVATE
            case 0x0084: // WM_NCHITTEST
            {
                var l = lParam.ToInt64();
                var screen = new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF));
                if (InPill(screen, 0)) SetHot(true);
                // Over the maximize button: the browser window answers (HTMAXBUTTON there gives snap layouts).
                if (_hot && Over(_max, screen)) { handled = true; return new IntPtr(-1); } // HTTRANSPARENT
                break;
            }
        }
        return IntPtr.Zero;
    }

    private bool Over(FrameworkElement e, Point screen)
    {
        if (!e.IsVisible) return false;
        try
        {
            var p = e.PointFromScreen(screen);
            return p.X >= 0 && p.Y >= 0 && p.X < e.ActualWidth && p.Y < e.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Whether a screen point (pixels) is on the pill, give or take <paramref name="slack"/> pixels.</summary>
    internal bool InPill(Point screen, double slack)
    {
        if (!IsVisible || _shown < 0.05) return false;
        var r = PillScreenRect();
        return !r.IsEmpty && screen.X >= r.Left - slack && screen.X < r.Right + slack && screen.Y >= r.Top - slack && screen.Y < r.Bottom + slack;
    }

    /// <summary>The pill's rectangle on the screen, in pixels.</summary>
    internal Rect PillScreenRect()
    {
        try
        {
            var a = _pill.PointToScreen(new Point(0, 0));
            var b = _pill.PointToScreen(new Point(_pill.ActualWidth, _pill.ActualHeight));
            return new Rect(a, b);
        }
        catch (InvalidOperationException) { return Rect.Empty; }
    }

    /// <summary>The maximize button's rectangle on the screen, in pixels.</summary>
    internal Rect MaxScreenRect()
    {
        try
        {
            var a = _max.PointToScreen(new Point(0, 0));
            var b = _max.PointToScreen(new Point(_max.ActualWidth, _max.ActualHeight));
            return new Rect(a, b);
        }
        catch (InvalidOperationException) { return Rect.Empty; }
    }

    internal bool OverMax(Point screen) => _hot && IsVisible && _shown > 0.5 && Over(_max, screen);

    internal void SetMaxHot(bool hot)
    {
        if (hot) LightOnly(_max);
        else if (_light.TryGetValue(_max, out var light)) light(false);
    }

    internal void SetMaximized(bool maximized)
    {
        _max.Content = maximized ? Glyph.Restore : Glyph.Maximize;
        System.Windows.Automation.AutomationProperties.SetName(_max, maximized ? "Restore" : "Maximize");
    }

    internal void SetHot(bool hot)
    {
        if (_hot == hot) return;
        _hot = hot;
        if (!hot) LightOnly(null);
        var ms = Motion.Reduced ? 0 : hot ? 120 : 200;
        _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(hot ? 1 : IdleOpacity, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        HotChanged?.Invoke(hot);
    }

    /// <summary>How much of the overlay shows: 1 with the bar folded away, 0 with the full bar down (it has its own buttons).</summary>
    internal void SetShown(double shown)
    {
        _shown = shown;
        _root.Opacity = shown;
        _root.IsHitTestVisible = shown > 0.5;
    }

    /// <summary>
    /// Lays the overlay along the top of <paramref name="frame"/> (the window's visible area), in screen pixels: its full width,
    /// its own height at its own scaling.
    /// </summary>
    internal void Follow(FrameworkElement frame)
    {
        if (_hwnd == IntPtr.Zero) return;
        Point a, b;
        try
        {
            a = frame.PointToScreen(new Point(0, 0));
            b = frame.PointToScreen(new Point(frame.ActualWidth, 0));
        }
        catch (InvalidOperationException) { return; }
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        int x = (int)Math.Round(a.X), y = (int)Math.Round(a.Y), w = Math.Max(1, (int)Math.Round(b.X - a.X)), h = (int)Math.Ceiling(OverlayHeight * scale);
        if (GetWindowRect(_hwnd, out var r) && r.Left == x && r.Top == y && r.Right - r.Left == w && r.Bottom - r.Top == h) return;
        const uint NoZOrder = 0x4, NoActivate = 0x10, NoOwnerZOrder = 0x200;
        SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, NoZOrder | NoActivate | NoOwnerZOrder);
    }

    // ---- Windows ----

    [StructLayout(LayoutKind.Sequential)] private struct Pt { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RectI { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Pt p);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    private FrameworkElement? _pressed;
    private long _lastDown;
    private Pt _lastDownAt;
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RectI r);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetSystemMenu(IntPtr hwnd, bool revert);
    [DllImport("user32.dll")] private static extern bool EnableMenuItem(IntPtr menu, uint id, uint flags);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    private static IntPtr MakeLParam(int x, int y) => new((y << 16) | (x & 0xFFFF));
}
