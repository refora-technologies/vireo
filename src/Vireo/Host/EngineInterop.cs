using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using static Vireo.Host.Win32;

namespace Vireo.Host;

/// <summary>
/// The parts of the engine's composition controller that its .NET wrapper leaves out: passing a drag from Windows to a web
/// view (ICoreWebView2CompositionController3) and a web view's accessibility tree (ICoreWebView2CompositionController2).
/// Called on the engine's own COM object, as the engine documents them.
/// </summary>
internal static unsafe class EngineCom
{
    private static readonly Guid IidController2 = new("0b6a3d24-49cb-4806-ba20-b5e0734a7b26");
    private static readonly Guid IidController3 = new("9570570e-4d76-4361-9ee1-f04d0dbdfb1e");
    private static FieldInfo? s_raw;

    /// <summary>The engine's COM interface <paramref name="iid"/> on a composition controller (released by the caller), or zero.</summary>
    public static IntPtr Query(CoreWebView2CompositionController controller, Guid iid)
    {
        s_raw ??= typeof(CoreWebView2Controller).GetField("_rawNative", BindingFlags.Instance | BindingFlags.NonPublic);
        if (s_raw?.GetValue(controller) is not { } raw) return IntPtr.Zero;
        var unknown = Marshal.GetIUnknownForObject(raw);
        try { return Marshal.QueryInterface(unknown, in iid, out var p) == 0 ? p : IntPtr.Zero; }
        finally { Marshal.Release(unknown); }
    }

    private static IntPtr Slot(IntPtr com, int index) => *(*(IntPtr**)com + index);

    // ICoreWebView2CompositionController3, after IUnknown (0-2), ICoreWebView2CompositionController (3-10) and
    // ICoreWebView2CompositionController2 (11): DragEnter 12, DragLeave 13, DragOver 14, Drop 15.

    public static int DragEnter(CoreWebView2CompositionController c, IntPtr data, int keys, POINT p)
    {
        var com = Query(c, IidController3);
        if (com == IntPtr.Zero) return 0;
        try
        {
            uint effect = 0;
            var f = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, POINT, uint*, int>)Slot(com, 12);
            return f(com, data, (uint)keys, p, &effect) == 0 ? (int)effect : 0;
        }
        finally { Marshal.Release(com); }
    }

    public static void DragLeave(CoreWebView2CompositionController c)
    {
        var com = Query(c, IidController3);
        if (com == IntPtr.Zero) return;
        try { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(com, 13))(com); }
        finally { Marshal.Release(com); }
    }

    public static int DragOver(CoreWebView2CompositionController c, int keys, POINT p)
    {
        var com = Query(c, IidController3);
        if (com == IntPtr.Zero) return 0;
        try
        {
            uint effect = 0;
            var f = (delegate* unmanaged[Stdcall]<IntPtr, uint, POINT, uint*, int>)Slot(com, 14);
            return f(com, (uint)keys, p, &effect) == 0 ? (int)effect : 0;
        }
        finally { Marshal.Release(com); }
    }

    public static int Drop(CoreWebView2CompositionController c, IntPtr data, int keys, POINT p)
    {
        var com = Query(c, IidController3);
        if (com == IntPtr.Zero) return 0;
        try
        {
            uint effect = 0;
            var f = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, POINT, uint*, int>)Slot(com, 15);
            return f(com, data, (uint)keys, p, &effect) == 0 ? (int)effect : 0;
        }
        finally { Marshal.Release(com); }
    }

    /// <summary>The web view's accessibility tree (a UI Automation provider; released by the caller), or zero.</summary>
    public static IntPtr AutomationProvider(CoreWebView2CompositionController c)
    {
        var com = Query(c, IidController2);
        if (com == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            IntPtr provider;
            var f = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(com, 11);
            return f(com, &provider) == 0 ? provider : IntPtr.Zero;
        }
        finally { Marshal.Release(com); }
    }
}

/// <summary>A drag from another program passed on to a web page (the page decides what a drop does).</summary>
internal static class EngineDrag
{
    public static int Enter(IInputTarget? t, IntPtr data, int keys, POINT p) =>
        t?.Composition is { } c && data != IntPtr.Zero ? Safe(() => EngineCom.DragEnter(c, data, keys, p)) : 0;

    public static int Over(IInputTarget? t, int keys, POINT p) => t?.Composition is { } c ? Safe(() => EngineCom.DragOver(c, keys, p)) : 0;

    public static void Leave(IInputTarget? t) { if (t?.Composition is { } c) Safe(() => { EngineCom.DragLeave(c); return 0; }); }

    public static int Drop(IInputTarget? t, IntPtr data, int keys, POINT p) =>
        t?.Composition is { } c && data != IntPtr.Zero ? Safe(() => EngineCom.Drop(c, data, keys, p)) : 0;

    private static int Safe(Func<int> f)
    {
        try { return f(); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { return 0; }
    }
}

/// <summary>Touch and pen input, described to the engine the way Windows describes it to Vireo (every detail it has).</summary>
internal static class PointerInput
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_INFO
    {
        public int pointerType;
        public uint pointerId, frameId, pointerFlags;
        public IntPtr sourceDevice, hwndTarget;
        public POINT ptPixelLocation, ptHimetricLocation, ptPixelLocationRaw, ptHimetricLocationRaw;
        public uint dwTime, historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags, touchMask;
        public RECT rcContact, rcContactRaw;
        public uint orientation, pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_PEN_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint penFlags, penMask, pressure, rotation;
        public int tiltX, tiltY;
    }

    [DllImport("user32.dll")] private static extern bool GetPointerTouchInfo(uint id, out POINTER_TOUCH_INFO info);
    [DllImport("user32.dll")] private static extern bool GetPointerPenInfo(uint id, out POINTER_PEN_INFO info);
    [DllImport("user32.dll")] private static extern bool GetPointerDeviceRects(IntPtr device, out RECT deviceRect, out RECT displayRect);

    /// <summary>The engine's description of a touch or pen pointer, its points relative to the web view at <paramref name="bounds"/>.</summary>
    public static CoreWebView2PointerInfo? Describe(CoreWebView2Environment env, uint id, int type, IntPtr hwnd, RECT bounds)
    {
        POINTER_INFO pi;
        POINTER_TOUCH_INFO touch = default;
        POINTER_PEN_INFO pen = default;
        if (type == 2) { if (!GetPointerTouchInfo(id, out touch)) return null; pi = touch.pointerInfo; }
        else { if (!GetPointerPenInfo(id, out pen)) return null; pi = pen.pointerInfo; }

        var info = env.CreateCoreWebView2PointerInfo();
        info.PointerKind = (uint)pi.pointerType;
        info.PointerId = pi.pointerId;
        info.FrameId = pi.frameId;
        info.PointerFlags = pi.pointerFlags;
        if (GetPointerDeviceRects(pi.sourceDevice, out var device, out var display))
        {
            info.PointerDeviceRect = new System.Drawing.Rectangle(device.Left, device.Top, device.Width, device.Height);
            info.DisplayRect = new System.Drawing.Rectangle(display.Left, display.Top, display.Width, display.Height);
        }
        info.PixelLocation = Local(hwnd, pi.ptPixelLocation, bounds);
        info.HimetricLocation = new System.Drawing.Point(pi.ptHimetricLocation.X, pi.ptHimetricLocation.Y);
        info.PixelLocationRaw = Local(hwnd, pi.ptPixelLocationRaw, bounds);
        info.HimetricLocationRaw = new System.Drawing.Point(pi.ptHimetricLocationRaw.X, pi.ptHimetricLocationRaw.Y);
        info.Time = pi.dwTime;
        info.HistoryCount = pi.historyCount;
        info.InputData = pi.InputData;
        info.KeyStates = pi.dwKeyStates;
        info.PerformanceCount = pi.PerformanceCount;
        info.ButtonChangeKind = pi.ButtonChangeType;
        if (type == 2)
        {
            info.TouchFlags = touch.touchFlags;
            info.TouchMask = touch.touchMask;
            info.TouchContact = LocalRect(hwnd, touch.rcContact, bounds);
            info.TouchContactRaw = LocalRect(hwnd, touch.rcContactRaw, bounds);
            info.TouchOrientation = touch.orientation;
            info.TouchPressure = touch.pressure;
        }
        else
        {
            info.PenFlags = pen.penFlags;
            info.PenMask = pen.penMask;
            info.PenPressure = pen.pressure;
            info.PenRotation = pen.rotation;
            info.PenTiltX = pen.tiltX;
            info.PenTiltY = pen.tiltY;
        }
        return info;
    }

    private static System.Drawing.Point Local(IntPtr hwnd, POINT screen, RECT bounds)
    {
        var p = screen;
        ScreenToClient(hwnd, ref p);
        return new System.Drawing.Point(p.X - bounds.Left, p.Y - bounds.Top);
    }

    private static System.Drawing.Rectangle LocalRect(IntPtr hwnd, RECT screen, RECT bounds)
    {
        var tl = Local(hwnd, new POINT(screen.Left, screen.Top), bounds);
        return new System.Drawing.Rectangle(tl.X, tl.Y, screen.Width, screen.Height);
    }
}
