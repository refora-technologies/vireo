using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Spectra;

/// <summary>The few Windows calls WPF does not wrap.</summary>
internal static class Native
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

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

    /// <summary>What Windows takes a point of the window to be (2 = title bar, which drags; 1 = Spectra's own), for the self-test.</summary>
    public static int HitTest(Window window, Point screenPixels)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var l = ((int)screenPixels.Y << 16) | ((int)screenPixels.X & 0xFFFF);
        return (int)SendMessage(hwnd, 0x0084 /* WM_NCHITTEST */, IntPtr.Zero, l);
    }

    /// <summary>
    /// A picture of the window's area made only from Spectra's own windows (the window, its menus, notices and boxes, in
    /// their real order), each asked to draw itself: whatever else is on the screen (another program in front) is never
    /// read, so a test's pictures show nothing of the person's own screen.
    /// </summary>
    public static System.Drawing.Bitmap CaptureOwnWindows(Window main)
    {
        var (x, y, width, height) = WindowBounds(main);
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

    /// <summary>
    /// A see-through popup of Spectra's own (a notice, a card with its shadow) drawn by WPF with its transparency, as it is on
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
    public static void FlashTaskbar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        const uint Tray = 2, UntilForeground = 12;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Hwnd = hwnd, Flags = Tray | UntilForeground, Count = 3, Timeout = 0 };
        _ = FlashWindowEx(ref info);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    /// <summary>
    /// A popup (a separate window WPF draws above the page) is made "always on top" by WPF, so it floats over every program.
    /// This takes that away and puts it directly above <paramref name="owner"/> in the stack of windows: over Spectra, never
    /// over anything that is in front of Spectra.
    /// </summary>
    public static void KeepJustAbove(System.Windows.Controls.Primitives.Popup popup, Window owner)
    {
        if (popup.Child is null || PresentationSource.FromVisual(popup.Child) is not HwndSource source) return;
        var me = source.Handle;
        var ownerHandle = new WindowInteropHelper(owner).Handle;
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

    /// <summary>Windows 11 22H2 or later: the version that draws Mica behind an app's own window (DWMWA_SYSTEMBACKDROP_TYPE).</summary>
    public static bool CanUseMica => Environment.OSVersion.Version.Build >= 22621;

    /// <summary>
    /// Mica, the Windows 11 material: the window's frame is drawn by Windows from the desktop picture, softly, in the look's tone,
    /// so the browser takes its colour from the person's own wallpaper the way Windows' own apps do. WPF then leaves every part it
    /// does not paint see-through. False (and nothing changed) where Windows cannot do it.
    /// </summary>
    /// <summary>The materials Windows 11 can draw behind a window (DWM_SYSTEMBACKDROP_TYPE).</summary>
    public enum Backdrop { Mica = 2, Acrylic = 3, MicaAlt = 4 }

    public static bool UseMica(Window window, Backdrop kind = Backdrop.Mica)
    {
        if (!CanUseMica) return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || HwndSource.FromHwnd(hwnd) is not { CompositionTarget: { } target }) return false;
        target.BackgroundColor = System.Windows.Media.Colors.Transparent;
        var all = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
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
    public static void RoundWindow(IntPtr hwnd, int width, int height, int radius)
    {
        if (hwnd == IntPtr.Zero || width <= 0 || height <= 0) return;
        var region = radius <= 0 ? IntPtr.Zero : CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
        _ = SetWindowRgn(hwnd, region, true);
    }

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
}
