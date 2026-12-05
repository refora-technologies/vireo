using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace Vireo.Host;

/// <summary>
/// Windows' compositor (Windows.UI.Composition), as Vireo's windows use it: every window is a tree of visuals that Windows
/// itself puts on the screen (the Desktop Window Manager), on the graphics card, without Vireo drawing anything. Web pages and
/// Vireo's own interface (itself a web page) are visuals in that tree, drawn by the engine. Moves, fades and size changes
/// of those visuals run inside the compositor, so they stay smooth even while the window's thread is busy.
/// One compositor serves every window of the window thread.
/// </summary>
internal static class Composition
{
    private static object? s_queue; // the window thread's DispatcherQueueController, held for as long as Vireo runs
    private static Compositor? s_compositor;

    /// <summary>The compositor of the window thread (made on first use, on that thread).</summary>
    public static Compositor Compositor
    {
        get
        {
            if (s_compositor is not null) return s_compositor;
            EnsureDispatcherQueue();
            return s_compositor = new Compositor();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;
        public int ThreadType;    // DQTYPE_THREAD_CURRENT = 2
        public int ApartmentType; // DQTAT_COM_STA = 2
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

    /// <summary>The compositor needs a DispatcherQueue on its thread; the window thread's message loop runs it.</summary>
    private static void EnsureDispatcherQueue()
    {
        if (s_queue is not null || Windows.System.DispatcherQueue.GetForCurrentThread() is not null) return;
        var options = new DispatcherQueueOptions { Size = Marshal.SizeOf<DispatcherQueueOptions>(), ThreadType = 2, ApartmentType = 2 };
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out var raw));
        s_queue = Windows.System.DispatcherQueueController.FromAbi(raw);
        Marshal.Release(raw);
    }

    private static readonly Guid IidCompositorDesktopInterop = new("29E691FA-4567-4DCA-B319-D0F207EB6807");

    /// <summary>
    /// The compositor's target for a window of Vireo's: its visual tree is what the window shows. The window must have no
    /// drawing surface of its own (WS_EX_NOREDIRECTIONBITMAP), so nothing else is ever drawn there.
    /// </summary>
    public static unsafe DesktopWindowTarget CreateTarget(IntPtr hwnd)
    {
        var compositor = ((IWinRTObject)Compositor).NativeObject.ThisPtr;
        var iid = IidCompositorDesktopInterop;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(compositor, in iid, out var interop));
        try
        {
            // ICompositorDesktopInterop::CreateDesktopWindowTarget(HWND, BOOL isTopmost, IDesktopWindowTarget**), after IUnknown's three.
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)(*(*(IntPtr**)interop + 3));
            IntPtr target;
            Marshal.ThrowExceptionForHR(create(interop, hwnd, 0, &target));
            try { return DesktopWindowTarget.FromAbi(target); }
            finally { Marshal.Release(target); }
        }
        finally { Marshal.Release(interop); }
    }

    /// <summary>
    /// A visual as a plain COM object, the form the engine takes it in (CoreWebView2CompositionController.RootVisualTarget):
    /// the engine joins its own visuals (the page) to it.
    /// </summary>
    public static object AsComObject(Visual visual)
    {
        var raw = ((IWinRTObject)visual).NativeObject.ThisPtr;
        return Marshal.GetObjectForIUnknown(raw);
    }

    /// <summary>A plain colour fill.</summary>
    public static SpriteVisual Fill(Windows.UI.Color color)
    {
        var c = Compositor;
        var fill = c.CreateSpriteVisual();
        fill.Brush = c.CreateColorBrush(color);
        fill.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        return fill;
    }

    public static Windows.UI.Color Color(System.Windows.Media.Color c) => Windows.UI.Color.FromArgb(c.A, c.R, c.G, c.B);
}
