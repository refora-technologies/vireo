using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Vireo;

/// <summary>The few Windows calls WPF does not wrap.</summary>
internal static class Native
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    /// <summary>A window's top edge and height on the screen, in pixels (for the self-test).</summary>
    internal static (int Top, int Height) TopAndHeightForTest(IntPtr hwnd) => GetWindowRect(hwnd, out var r) ? (r.Top, r.Bottom - r.Top) : (0, 0);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags; public uint Count; public uint Timeout; }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>What Windows takes a point of the window to be (2 = title bar, which drags; 1 = Vireo's own), for the self-test.</summary>
    public static int HitTest(Window window, Point screenPixels)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var l = ((int)screenPixels.Y << 16) | ((int)screenPixels.X & 0xFFFF);
        return (int)SendMessage(hwnd, 0x0084 /* WM_NCHITTEST */, IntPtr.Zero, l);
    }

    /// <summary>Sends a message and waits for it to be handled (the self-test's way of making the window's thread wait).</summary>
    internal static void SendForTest(IntPtr hwnd, int msg) => SendMessage(hwnd, msg, IntPtr.Zero, IntPtr.Zero);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeoutMs, out IntPtr result);

    /// <summary>
    /// Whether the window inside <paramref name="host"/> (a page's, which belongs to the page engine) answers a message that
    /// does nothing within <paramref name="ms"/>: false while the engine is too busy to take one. Call it off the window's
    /// thread (it waits). True when there is no such window.
    /// </summary>
    internal static bool InnerWindowAnswers(IntPtr host, int ms)
    {
        var inner = EngineWindowIn(host);
        if (inner == IntPtr.Zero) return true;
        const uint AbortIfHung = 0x0002, ErrorOnExit = 0x0020;
        return SendMessageTimeout(inner, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, AbortIfHung | ErrorOnExit, (uint)ms, out _) != IntPtr.Zero
            || Marshal.GetLastWin32Error() == 1400 /* ERROR_INVALID_WINDOW_HANDLE: gone, nothing to wait for */;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    /// <summary>Whether a Ctrl key is held down now (whichever window has the keyboard).</summary>
    internal static bool CtrlIsDown() => (GetAsyncKeyState(0x11 /* VK_CONTROL */) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    /// <summary>The window with the keyboard, when it belongs to another process (a page's, the engine's); else zero.</summary>
    internal static IntPtr FocusInOtherProcess()
    {
        var focus = GetFocus();
        if (focus == IntPtr.Zero) return IntPtr.Zero;
        GetWindowThreadProcessId(focus, out var pid);
        return pid == (uint)Environment.ProcessId ? IntPtr.Zero : focus;
    }

    internal static bool IsInside(IntPtr host, IntPtr window) => host != IntPtr.Zero && IsChild(host, window);

    /// <summary>
    /// The first window inside a page's host that belongs to another process (the page engine's: the host's own child is
    /// Vireo's, made by the engine's library in this process). Zero: none yet.
    /// </summary>
    private static IntPtr EngineWindowIn(IntPtr host)
    {
        var found = IntPtr.Zero;
        var self = (uint)Environment.ProcessId;
        EnumChildWindows(host, (h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid == self) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, IntPtr> s_engineWindows = new();

    /// <summary>
    /// A window of the engine's main process (Chromium's own, on its main thread), found among the windows of the desktop and
    /// the message-only ones. Zero: none (yet). Kept per process once found.
    /// </summary>
    internal static IntPtr EngineWindowOfProcess(int pid)
    {
        if (s_engineWindows.TryGetValue(pid, out var known) && IsWindow(known)) return known;
        var found = IntPtr.Zero;
        bool Chromium(IntPtr h)
        {
            if (GetWindowThreadProcessId(h, out var owner) == 0 || owner != pid) return false;
            var cls = new System.Text.StringBuilder(64);
            _ = GetClassName(h, cls, cls.Capacity);
            return cls.ToString().StartsWith("Chrome_", StringComparison.Ordinal) || cls.ToString().StartsWith("Base_PowerMessageWindow", StringComparison.Ordinal);
        }
        EnumWindows((h, _) => { if (!Chromium(h)) return true; found = h; return false; }, IntPtr.Zero);
        for (var h = FindWindowEx(new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, null, null); found == IntPtr.Zero && h != IntPtr.Zero;
             h = FindWindowEx(new IntPtr(-3), h, null, null))
            if (Chromium(h)) found = h;
        if (found != IntPtr.Zero) s_engineWindows[pid] = found;
        return found;
    }

    /// <summary>
    /// Whether the engine's main process takes a message within <paramref name="ms"/> (call it off the window's thread: it
    /// waits). True when it has no window to ask, or the window is gone.
    /// </summary>
    internal static bool EngineProcessAnswers(int pid, int ms)
    {
        var w = EngineWindowOfProcess(pid);
        if (w == IntPtr.Zero) return true;
        const uint AbortIfHung = 0x0002, ErrorOnExit = 0x0020;
        return SendMessageTimeout(w, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, AbortIfHung | ErrorOnExit, (uint)ms, out _) != IntPtr.Zero
            || Marshal.GetLastWin32Error() == 1400;
    }

    /// <summary>The engine's window inside a host: its class and whose it is (for the self-test).</summary>
    internal static string InnerWindowForTest(IntPtr host)
    {
        var inner = EngineWindowIn(host);
        if (inner == IntPtr.Zero) return "none";
        var cls = new System.Text.StringBuilder(128);
        _ = GetClassName(inner, cls, cls.Capacity);
        GetWindowThreadProcessId(inner, out var pid);
        string who;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); who = p.ProcessName; } catch { who = "?"; }
        return $"{cls} of {who}";
    }

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>The windows inside a window (a page's own windows among them), with their class and place, for the self-test.</summary>
    internal static List<(IntPtr Hwnd, string Class, Rect Place, bool Visible)> ChildWindowsForTest(IntPtr parent)
    {
        var found = new List<(IntPtr, string, Rect, bool)>();
        EnumChildWindows(parent, (h, _) =>
        {
            var cls = new System.Text.StringBuilder(128);
            _ = GetClassName(h, cls, cls.Capacity);
            GetWindowRect(h, out var r);
            found.Add((h, cls.ToString(), r, IsWindowVisible(h)));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    /// <summary>
    /// What the screen shows at one point, read again and again on a thread of its own until <paramref name="ms"/> have
    /// passed: (time in ms, colour as 0xBBGGRR). What a person sees, frame by frame, for the self-test.
    /// </summary>
    internal static List<(double Ms, uint Colour)> WatchScreenPointForTest(int x, int y, int ms)
    {
        var seen = new List<(double, uint)>();
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, 1, 1);
        var old = SelectObject(mem, bmp);
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < ms)
            {
                BitBlt(mem, 0, 0, 1, 1, screen, x, y, 0x00CC0020 /* SRCCOPY */);
                seen.Add((clock.Elapsed.TotalMilliseconds, GetPixel(mem, 0, 0)));
            }
        }
        finally
        {
            SelectObject(mem, old);
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
        return seen;
    }

    /// <summary>
    /// One notch of a real mouse wheel (WM_MOUSEWHEEL, 120 a notch), posted straight to a page's window at a point of the
    /// screen: the page takes it as it takes a wheel's, while the mouse itself is never touched. For the self-test.
    /// </summary>
    internal static void PostWheelForTest(IntPtr hwnd, int delta, int screenX, int screenY) =>
        PostMessage(hwnd, 0x020A, (IntPtr)((delta & 0xFFFF) << 16), (IntPtr)((screenY << 16) | (screenX & 0xFFFF)));

    /// <summary>What a given window makes of a screen point (WM_NCHITTEST), for the self-test.</summary>
    public static int HitTest(IntPtr hwnd, Point screenPixels)
    {
        var l = ((int)screenPixels.Y << 16) | ((int)screenPixels.X & 0xFFFF);
        return (int)SendMessage(hwnd, 0x0084 /* WM_NCHITTEST */, IntPtr.Zero, l);
    }

    /// <summary>Which window is under a point (class, and whose), for the self-test.</summary>
    public static string WindowAtForTest(Point screenPixels)
    {
        var hwnd = WindowFromPoint(new POINT { X = (int)screenPixels.X, Y = (int)screenPixels.Y });
        var cls = new System.Text.StringBuilder(64);
        _ = GetClassName(hwnd, cls, cls.Capacity);
        GetWindowThreadProcessId(hwnd, out var pid);
        return $"{cls} ({(pid == Environment.ProcessId ? "Vireo" : "other")})";
    }

    /// <summary>The same, asked of whichever window is under the point (a page's own window, over the page), for the self-test.</summary>
    public static int HitTestUnder(Point screenPixels)
    {
        var hwnd = WindowFromPoint(new POINT { X = (int)screenPixels.X, Y = (int)screenPixels.Y });
        if (hwnd == IntPtr.Zero) return 0;
        var l = ((int)screenPixels.Y << 16) | ((int)screenPixels.X & 0xFFFF);
        return (int)SendMessage(hwnd, 0x0084 /* WM_NCHITTEST */, IntPtr.Zero, l);
    }

    /// <summary>
    /// A picture of the window's area made only from Vireo's own windows (the window, its menus, notices and boxes, in
    /// their real order), each asked to draw itself: whatever else is on the screen (another program in front) is never
    /// read, so a test's pictures show nothing of the person's own screen.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    /// <summary>Whether the window on top at this screen point (in pixels) is one of Vireo's (a page inside it counts).</summary>
    public static bool IsOwnWindowAt(int x, int y)
    {
        var root = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2 /* GA_ROOT */);
        return root != IntPtr.Zero && GetWindowThreadProcessId(root, out var pid) != 0 && pid == (uint)Environment.ProcessId;
    }

    public static System.Drawing.Bitmap CaptureOwnWindows(Window main) => CaptureOwnWindows(new WindowInteropHelper(main).Handle);

    public static System.Drawing.Bitmap CaptureOwnWindows(IntPtr main)
    {
        GetWindowRect(main, out var mr);
        var (x, y, width, height) = (mr.Left, mr.Top, mr.Right - mr.Left, mr.Bottom - mr.Top);
        var picture = new System.Drawing.Bitmap(Math.Max(1, width), Math.Max(1, height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = System.Drawing.Graphics.FromImage(picture);
        g.Clear(System.Drawing.Color.Black);
        var me = (uint)Environment.ProcessId;
        var mine = new List<IntPtr>();
        EnumWindows((hwnd, _) => { if (IsWindowVisible(hwnd) && GetWindowThreadProcessId(hwnd, out var pid) != 0 && pid == me) mine.Add(hwnd); return true; }, IntPtr.Zero);
        mine.Reverse(); // the list runs front to back: draw the back first
        foreach (var hwnd in mine)
        {
            if (!GetWindowRect(hwnd, out var r)) continue;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w <= 0 || h <= 0 || r.Right <= x || r.Left >= x + width || r.Bottom <= y || r.Top >= y + height) continue;
            // A see-through popup (a notice, a card with its shadow) is drawn with its own transparency, as it is on screen;
            // a plain window is drawn whole.
            if ((GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */) & 0x80000 /* WS_EX_LAYERED */) != 0 && PrintSeeThrough(hwnd, w, h) is { } layered)
            {
                using (layered) g.DrawImage(layered, r.Left - x, r.Top - y);
                continue;
            }
            // A window drawn by Windows' compositor (a browser window on the new frame: its interface and pages are layers
            // PrintWindow cannot see) is read the compositor's way; it covers the window's visible frame.
            if (IsCompositedWindow(hwnd) && Host.WindowCapture.Take(hwnd) is { } composed)
            {
                using (composed)
                {
                    var at = VisibleBounds(hwnd, r);
                    g.DrawImage(composed, at.Left - x, at.Top - y, composed.Width, composed.Height);
                }
                continue;
            }
            using var part = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var pg = System.Drawing.Graphics.FromImage(part))
            {
                var dc = pg.GetHdc();
                try { _ = PrintWindow(hwnd, dc, 2); } // 2: the full content, the page engine's too
                finally { pg.ReleaseHdc(dc); }
            }
            g.DrawImage(part, r.Left - x, r.Top - y);
        }
        return picture;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    /// <summary>Whether the window is one of the new frame's (Host.Surface): its content lives in compositor layers.</summary>
    private static bool IsCompositedWindow(IntPtr hwnd)
    {
        var cls = new System.Text.StringBuilder(64);
        _ = GetClassName(hwnd, cls, cls.Capacity);
        return cls.ToString() == "VireoWindow";
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    /// <summary>The top left of the window's visible frame on the screen (where a picture of it starts).</summary>
    internal static (int Left, int Top) VisibleOrigin(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var r);
        var v = VisibleBounds(hwnd, r);
        return (v.Left, v.Top);
    }

    /// <summary>The window's visible frame on the screen (without Windows' invisible resize border).</summary>
    private static Rect VisibleBounds(IntPtr hwnd, Rect fallback) =>
        DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var r, Marshal.SizeOf<Rect>()) == 0 ? r : fallback;

    /// <summary>
    /// A see-through popup of Vireo's own (a notice, a card with its shadow) drawn by WPF with its transparency, as it is on
    /// screen (Windows' own copy of such a window comes back black where it is clear). Null when it holds a web page (a
    /// window of its own, which WPF cannot draw): then it is copied as a plain window.
    /// </summary>
    private static System.Drawing.Bitmap? PrintSeeThrough(IntPtr hwnd, int w, int h)
    {
        if (GetWindow(hwnd, 5 /* GW_CHILD */) != IntPtr.Zero) return null;
        if (HwndSource.FromHwnd(hwnd) is not { RootVisual: System.Windows.Media.Visual root }) return null;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(root);
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(root);
        var data = new byte[w * h * 4];
        rtb.CopyPixels(data, w * 4, 0);
        var picture = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var locked = picture.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        for (var row = 0; row < h; row++) Marshal.Copy(data, row * w * 4, locked.Scan0 + row * locked.Stride, w * 4);
        picture.UnlockBits(locked);
        return picture;
    }

    /// <summary>Lights the window's taskbar button until the window is brought forward (how Windows apps say "something finished").</summary>
    public static void FlashTaskbar(Window window) => FlashTaskbar(new WindowInteropHelper(window).Handle);

    public static void FlashTaskbar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        const uint Tray = 2, UntilForeground = 12;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Hwnd = hwnd, Flags = Tray | UntilForeground, Count = 3, Timeout = 0 };
        _ = FlashWindowEx(ref info);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    /// <summary>
    /// A popup (a separate window WPF draws above the page) is made "always on top" by WPF, so it floats over every program.
    /// This takes that away and puts it directly above <paramref name="owner"/> in the stack of windows: over Vireo, never
    /// over anything that is in front of Vireo.
    /// </summary>
    public static void KeepJustAbove(System.Windows.Controls.Primitives.Popup popup, Window owner) => KeepJustAbove(popup, new WindowInteropHelper(owner).Handle);

    public static void KeepJustAbove(System.Windows.Controls.Primitives.Popup popup, IntPtr ownerHandle)
    {
        if (popup.Child is null || PresentationSource.FromVisual(popup.Child) is not HwndSource source) return;
        var me = source.Handle;
        if (ownerHandle == IntPtr.Zero) return;
        const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10;
        _ = SetWindowPos(me, new IntPtr(-2) /* not topmost */, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
        // Placed after (below) the window that is just above the owner: that is, right on top of the owner.
        const uint Above = 3; // GW_HWNDPREV
        var aboveOwner = GetWindow(ownerHandle, Above);
        if (aboveOwner == me) return; // already there
        _ = SetWindowPos(me, aboveOwner == IntPtr.Zero ? IntPtr.Zero /* the top */ : aboveOwner, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
    }

    /// <summary>Every time <paramref name="popup"/> opens, it is put just above <paramref name="owner"/> (see <see cref="KeepJustAbove"/>).</summary>
    public static void KeepWithWindow(System.Windows.Controls.Primitives.Popup popup, Window owner) =>
        popup.Opened += (_, _) => KeepJustAbove(popup, owner);

    public static void KeepWithWindow(System.Windows.Controls.Primitives.Popup popup, IntPtr owner) =>
        popup.Opened += (_, _) => KeepJustAbove(popup, owner);

    private const int UseImmersiveDarkMode = 20;
    private const int WindowCornerPreference = 33;
    private const int RoundCorners = 2;

    /// <summary>Round corners (Windows 11) and a dark frame, so the window matches the rest of the browser.</summary>
    public static void StyleWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var dark = App.LightLook ? 0 : 1; // the frame follows the look
        var round = RoundCorners;
        _ = DwmSetWindowAttribute(hwnd, UseImmersiveDarkMode, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, WindowCornerPreference, ref round, sizeof(int));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    private const int SystemBackdropType = 38;
    /// <summary>Far enough in from the sides and bottom to cover any window (pixels).</summary>
    internal const int GlassReach = 20000;

    /// <summary>Windows 11 22H2 or later: the version that draws Mica behind an app's own window (DWMWA_SYSTEMBACKDROP_TYPE).</summary>
    public static bool CanUseMica => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>
    /// Mica, the Windows 11 material: the window's frame is drawn by Windows from the desktop picture, softly, in the look's tone,
    /// so the browser takes its colour from the person's own wallpaper the way Windows' own apps do. WPF then leaves every part it
    /// does not paint see-through. False (and nothing changed) where Windows cannot do it.
    /// </summary>
    /// <summary>The materials Windows 11 can draw behind a window (DWM_SYSTEMBACKDROP_TYPE).</summary>
    public enum Backdrop { Mica = 2, Acrylic = 3, MicaAlt = 4 }

    /// <summary>
    /// <paramref name="ownCaptionButtons"/>: the window draws its own minimize, maximize and close. The material still fills
    /// the window, but from its sides and bottom rather than its top, which is what keeps Windows from drawing its own caption
    /// buttons there too (it draws them in a glass top edge).
    /// </summary>
    public static bool UseMica(Window window, Backdrop kind = Backdrop.Mica, bool ownCaptionButtons = false)
    {
        if (!CanUseMica) return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || HwndSource.FromHwnd(hwnd) is not { CompositionTarget: { } target }) return false;
        target.BackgroundColor = System.Windows.Media.Colors.Transparent;
        var all = ownCaptionButtons ? new Margins { Left = GlassReach, Right = GlassReach, Top = 0, Bottom = GlassReach } : new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref all);
        var mica = (int)kind;
        return DwmSetWindowAttribute(hwnd, SystemBackdropType, ref mica, sizeof(int)) == 0;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    /// <summary>Moves the window with the mouse, as its title bar would (for a window whose "title bar" is drawn by a web page).</summary>
    public static void DragWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, 0x00A1 /* WM_NCLBUTTONDOWN */, new IntPtr(2) /* HTCAPTION */, IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    /// <summary>
    /// What a dim over <paramref name="owner"/> covers, in pixels: the browser window (Vireo's dialogs are owned by a 1 px
    /// stand-in at its centre, so its own owner is measured), or that window's screen's work area when it is maximized.
    /// </summary>
    public static (int X, int Y, int Width, int Height, int Dpi) CoverArea(Window owner)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        if (GetWindowRect(hwnd, out var r) && r.Right - r.Left <= 2 && r.Bottom - r.Top <= 2 && GetWindow(hwnd, 4 /* GW_OWNER */) is var real && real != IntPtr.Zero)
            hwnd = real;
        var screen = ScreenOf(hwnd);
        var dpi = screen?.Dpi > 0 ? screen.Dpi : 96;
        if (IsZoomed(hwnd) && screen is not null) return (screen.Work.X, screen.Work.Y, screen.Work.Width, screen.Work.Height, dpi);
        GetWindowRect(hwnd, out r);
        return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, dpi);
    }

    /// <summary>Puts a dialog's dim over its owner (see <see cref="CoverArea"/>): its size first, then exactly, in pixels, once it has a window.</summary>
    public static void Cover(Window dialog, Window owner)
    {
        var a = CoverArea(owner);
        var k = 96.0 / a.Dpi;
        dialog.Left = a.X * k; dialog.Top = a.Y * k; dialog.Width = a.Width * k; dialog.Height = a.Height * k;
        dialog.SourceInitialized += (_, _) =>
            Host.Win32.SetWindowPos(new WindowInteropHelper(dialog).Handle, IntPtr.Zero, a.X, a.Y, a.Width, a.Height,
                Host.Win32.SWP_NOACTIVATE | Host.Win32.SWP_NOZORDER | Host.Win32.SWP_NOOWNERZORDER);
    }

    /// <summary>A window's place and size in pixels (for the self-test).</summary>
    internal static (int X, int Y, int Width, int Height) RectOf(IntPtr hwnd) =>
        GetWindowRect(hwnd, out var r) ? (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : (0, 0, 0, 0);

    public static (int X, int Y, int Width, int Height) WindowBounds(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        GetWindowRect(hwnd, out var r);
        return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    /// <summary>
    /// Rounds the corners of a native child window (a web page), which WPF cannot clip. <paramref name="radius"/> and the size are
    /// in pixels; a radius of 0 makes it square again. Windows owns the region once it is set.
    /// </summary>
    public static void RoundWindow(IntPtr hwnd, int width, int height, int radius, Rect? hole = null, int topCut = 0)
    {
        if (hwnd == IntPtr.Zero || width <= 0 || height <= 0) return;
        var region = radius <= 0 ? IntPtr.Zero : CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
        // A cut along the top (in the window's own pixels): the hidden top bar has come down over that much of the page. The
        // page keeps its size and place; only what shows of it is less, and the window underneath (the bar) shows there.
        if (topCut > 0)
        {
            var below = CreateRectRgn(0, Math.Min(topCut, height), width, height);
            if (region == IntPtr.Zero) region = below;
            else
            {
                _ = CombineRgn(region, region, below, 1 /* RGN_AND */);
                _ = DeleteObject(below);
            }
        }
        // A hole (in the window's own pixels): that spot belongs to the window underneath (the floating caption pill's maximize
        // button, for snap layouts).
        if (hole is { } h && h.Right > 0 && h.Bottom > 0 && h.Left < width && h.Top < height)
        {
            if (region == IntPtr.Zero) region = CreateRectRgn(0, 0, width, height);
            var cut = CreateRectRgn(h.Left, h.Top, h.Right, h.Bottom);
            _ = CombineRgn(region, region, cut, 4 /* RGN_DIFF */);
            _ = DeleteObject(cut);
        }
        _ = SetWindowRgn(hwnd, region, true);
    }

    /// <summary>
    /// Cuts a native child window (a web page) to nothing: it stays shown (and so keeps drawing) with nothing of it to be
    /// seen. <see cref="RoundWindow"/> gives it its shape back.
    /// </summary>
    public static void ShowNothingOf(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero) _ = SetWindowRgn(hwnd, CreateRectRgn(0, 0, 0, 0), true);
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minSize, IntPtr maxSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCounters counters, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public int Size;
        public int PageFaultCount;
        public IntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }

    /// <summary>
    /// The memory a process has in use (its working set), read directly. (System.Diagnostics.Process takes a snapshot of every
    /// process on the computer to answer this for one; for twenty engine processes that made the menu wait.) Null if it ended.
    /// </summary>
    public static long? WorkingSetOf(int processId)
    {
        const uint QueryLimitedInformation = 0x1000;
        var handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var c = new ProcessMemoryCounters { Size = Marshal.SizeOf<ProcessMemoryCounters>() };
            return GetProcessMemoryInfo(handle, out c, c.Size) ? (long)c.WorkingSetSize : null;
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>Hints the OS to reclaim free pages from our working set, ideal after discarding tabs.</summary>
    public static void TrimWorkingSet()
    {
        try { SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1)); }
        catch { /* best effort */ }
    }

    // ---- Screens and window places (session memory) ----

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    private static Services.ScreenInfo? Describe(IntPtr monitor)
    {
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfo(monitor, ref info)) return null;
        var dpi = GetDpiForMonitor(monitor, 0 /* effective */, out var dx, out _) == 0 ? (int)dx : 96;
        static Services.PixelRect R(Rect r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return new Services.ScreenInfo(info.Device ?? "", R(info.Monitor), R(info.Work), dpi, (info.Flags & 1) != 0);
    }

    /// <summary>
    /// Self-tests only: the work area of the screen the test's windows stay on (a second monitor, when one is connected, so a
    /// test run never covers what the person is doing on the main one). Null: wherever they open.
    /// </summary>
    internal static Services.PixelRect? TestScreenWork;

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    /// <summary>How much wider and taller the window is than its inside (its frame and title bar), in screen pixels.</summary>
    internal static (int Width, int Height) FrameExtra(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var w) || !GetClientRect(hwnd, out var c)) return (0, 0);
        return (w.Right - w.Left - (c.Right - c.Left), w.Bottom - w.Top - (c.Bottom - c.Top));
    }

    /// <summary>The window's place on the screen, in pixels.</summary>
    internal static bool TryWindowRect(IntPtr hwnd, out Rect rect) => GetWindowRect(hwnd, out rect);

    /// <summary>Has Windows work out the window's frame again (WM_NCCALCSIZE), keeping its place and size.</summary>
    internal static void RefreshFrame(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 /* NOSIZE */ | 0x0002 /* NOMOVE */ | 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */ | 0x0020 /* FRAMECHANGED */);
    }

    /// <summary>Puts a window at a place and size in screen pixels, without activating it.</summary>
    internal static void PlaceWindow(IntPtr hwnd, int x, int y, int width, int height) =>
        SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */);

    /// <summary>Self-tests only: a window that opened off the test's screen is moved onto it (its size kept).</summary>
    internal static void KeepOnTestScreen(System.Windows.Window window) => KeepOnTestScreen(new System.Windows.Interop.WindowInteropHelper(window).Handle);

    internal static void KeepOnTestScreen(IntPtr hwnd)
    {
        if (TestScreenWork is not { } area) return;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return;
        var cx = (r.Left + r.Right) / 2;
        var cy = (r.Top + r.Bottom) / 2;
        if (cx >= area.X && cx < area.Right && cy >= area.Y && cy < area.Y + area.Height) return;
        SetWindowPos(hwnd, IntPtr.Zero, area.X + 40, area.Y + 40, 0, 0, 0x0001 /* NOSIZE */ | 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */);
    }

    /// <summary>Every screen connected now.</summary>
    public static List<Services.ScreenInfo> Screens()
    {
        var list = new List<Services.ScreenInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr _, ref Rect _, IntPtr _) => { if (Describe(m) is { } s) list.Add(s); return true; }, IntPtr.Zero);
        return list;
    }

    /// <summary>The screen most of the window is on.</summary>
    public static Services.ScreenInfo? ScreenOf(IntPtr hwnd) => hwnd == IntPtr.Zero ? null : Describe(MonitorFromWindow(hwnd, 2 /* nearest */));

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    /// <summary>Windows' own word on it (WPF learns of a maximize only after the window has already changed size).</summary>
    public static bool IsNormalShown(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsZoomed(hwnd) && !IsIconic(hwnd);

    /// <summary>The window's rectangle in screen pixels.</summary>
    public static Services.PixelRect PixelBounds(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var r);
        return new Services.PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>Moves and sizes a window in screen pixels, without bringing it forward.</summary>
    public static void MoveWindow(IntPtr hwnd, Services.PixelRect r)
    {
        const uint NoZOrder = 0x4, NoActivate = 0x10;
        if (hwnd != IntPtr.Zero) _ = SetWindowPos(hwnd, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, NoZOrder | NoActivate);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int size);

    /// <summary>
    /// Starting with Windows: the window goes just behind the program the person is using, never in front of it. With nothing
    /// of theirs in front (the desktop, the taskbar), it is left where Windows put it.
    /// </summary>
    public static void TuckBehindForeground(Window window) => TuckBehindForeground(new WindowInteropHelper(window).Handle);

    public static void TuckBehindForeground(IntPtr me)
    {
        var front = GetForegroundWindow();
        if (me == IntPtr.Zero || front == IntPtr.Zero || front == me) return;
        if (GetWindowThreadProcessId(front, out var pid) != 0 && pid == (uint)Environment.ProcessId) return;
        var cls = new System.Text.StringBuilder(64);
        _ = GetClassName(front, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return;
        const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10;
        _ = SetWindowPos(me, front, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
    }

    /// <summary>A picture of one window as it is now, page included (for the mini-mode move); null if it cannot be drawn.</summary>
    public static System.Windows.Media.Imaging.BitmapSource? Picture(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return null;
        try
        {
            using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                var dc = g.GetHdc();
                try { if (!PrintWindow(hwnd, dc, 2)) return null; }
                finally { g.ReleaseHdc(dc); }
            }
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                // The frame's corners and the Mica edge come through without alpha: the picture is drawn opaque.
                var source = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, data.Scan0, data.Stride * h, data.Stride);
                source.Freeze();
                return source;
            }
            finally { bmp.UnlockBits(data); }
        }
        catch { return null; }
    }

    // ---- Windows Restart Manager ----

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? commandLine, int flags);

    /// <summary>
    /// Asks Windows to start Vireo again with <paramref name="arguments"/> after it restarts the computer for an update (and
    /// when it signs back in with "restart apps" on). Not after a crash or a hang: the next start restores the tabs itself.
    /// </summary>
    public static void RegisterRestart(string arguments)
    {
        const int NoCrash = 1, NoHang = 2;
        try { _ = RegisterApplicationRestart(arguments, NoCrash | NoHang); } catch { /* older Windows */ }
    }
    /// <summary>
    /// Keeps a shown window out of sight (DWM "cloak") or lets it be seen: it keeps its place, size and focus meanwhile, so
    /// it can draw its first real frame before anyone sees it.
    /// </summary>
    public static void Cloak(Window window, bool on)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var value = on ? 1 : 0;
        try { _ = DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref value, sizeof(int)); } catch { /* no DWM: shown as it is */ }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Windows' own resize border beside a window (its frame plus padding: 8 px at 100%), in screen pixels.</summary>
    public static (int X, int Y) ResizeFrame(IntPtr hwnd)
    {
        try
        {
            var d = GetDpiForWindow(hwnd);
            if (d == 0) d = 96;
            var pad = GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, d);
            var x = GetSystemMetricsForDpi(32 /* SM_CXSIZEFRAME */, d) + pad;
            var y = GetSystemMetricsForDpi(33 /* SM_CYSIZEFRAME */, d) + pad;
            if (x > 0 && y > 0) return (x, y);
        }
        catch { /* older Windows: the usual size */ }
        return (8, 8);
    }

    /// <summary>
    /// How far a maximized window with a custom frame hangs off the screen on each side: Windows' resize border plus its
    /// padding, at the window's own scaling (8 px at 100%, more at 125-150%), in WPF units.
    /// </summary>
    public static Thickness MaximizedOverhang(Window window)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var d = (uint)Math.Round(dpi.PixelsPerInchX);
        try
        {
            var pad = GetSystemMetricsForDpi(92 /* SM_CXPADDEDBORDER */, d);
            var x = GetSystemMetricsForDpi(32 /* SM_CXSIZEFRAME */, d) + pad;
            var y = GetSystemMetricsForDpi(33 /* SM_CYSIZEFRAME */, d) + pad;
            if (x <= 0 || y <= 0) throw new InvalidOperationException();
            return new Thickness(x / dpi.DpiScaleX, y / dpi.DpiScaleY, x / dpi.DpiScaleX, y / dpi.DpiScaleY);
        }
        catch { return new Thickness(8 / dpi.DpiScaleX); }
    }
}
