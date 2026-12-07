using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Vireo.Host;

/// <summary>
/// A picture of one of Vireo's own windows as Windows' compositor shows it (its interface and pages included, which a
/// plain PrintWindow cannot see), through Windows.Graphics.Capture. Only the window asked for is read: nothing else on the
/// screen, whatever lies over it. For the self-test's pictures.
/// </summary>
internal static unsafe class WindowCapture
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, in Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor, in Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface(in Guid iid);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize;
        public int Format;
        public uint SampleCount, SampleQuality;
        public int Usage;
        public uint BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped { public IntPtr Data; public uint RowPitch, DepthPitch; }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk,
        out IntPtr device, out int level, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IidTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    /// <summary>Whether this Windows can take such pictures.</summary>
    public static bool Supported
    {
        get { try { return GraphicsCaptureSession.IsSupported(); } catch { return false; } }
    }

    /// <summary>The window's picture (its whole outer rectangle, as the compositor draws it); null when it cannot be taken.</summary>
    public static System.Drawing.Bitmap? Take(IntPtr hwnd, int timeoutMs = 2000)
    {
        if (!Supported) return null;
        IntPtr device = IntPtr.Zero, context = IntPtr.Zero, dxgi = IntPtr.Zero, inspectable = IntPtr.Zero;
        try
        {
            // 0x20: BGRA support (what the compositor hands over); 1: a hardware device; 7: D3D11_SDK_VERSION.
            if (D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out _, out context) < 0) return null;
            if (Marshal.QueryInterface(device, IidDxgiDevice, out dxgi) < 0) return null;
            if (CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable) < 0) return null;
            var d3d = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);

            var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
            var interop = factory.AsInterface<IGraphicsCaptureItemInterop>();
            var itemAbi = interop.CreateForWindow(hwnd, IidGraphicsCaptureItem);
            var item = GraphicsCaptureItem.FromAbi(itemAbi);
            Marshal.Release(itemAbi);

            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(d3d, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            System.Drawing.Bitmap? picture = null;
            using var got = new ManualResetEventSlim();
            pool.FrameArrived += (p, _) =>
            {
                if (got.IsSet) return;
                using var frame = p.TryGetNextFrame();
                if (frame is null) return;
                try { picture = Read(device, context, frame.Surface); }
                catch { picture = null; }
                got.Set();
            };
            session.StartCapture();
            got.Wait(timeoutMs);
            return picture;
        }
        catch { return null; }
        finally
        {
            if (inspectable != IntPtr.Zero) Marshal.Release(inspectable);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (device != IntPtr.Zero) Marshal.Release(device);
        }
    }

    /// <summary>
    /// Watches the window for <paramref name="ms"/>: every frame the compositor makes of it is read by <paramref name="look"/>
    /// (on a thread of its own, as it arrives) and what it says is kept, in order. Empty when pictures cannot be taken.
    /// </summary>
    public static Task<List<(double Ms, T Seen)>> WatchAsync<T>(IntPtr hwnd, int ms, Func<System.Drawing.Bitmap, T> look) =>
        Task.Run(() => Watch(hwnd, ms, look));

    private static List<(double Ms, T Seen)> Watch<T>(IntPtr hwnd, int ms, Func<System.Drawing.Bitmap, T> look)
    {
        var seen = new List<(double, T)>();
        if (!Supported) return seen;
        IntPtr device = IntPtr.Zero, context = IntPtr.Zero, dxgi = IntPtr.Zero, inspectable = IntPtr.Zero;
        try
        {
            if (D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out _, out context) < 0) return seen;
            if (Marshal.QueryInterface(device, IidDxgiDevice, out dxgi) < 0) return seen;
            if (CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable) < 0) return seen;
            var d3d = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
            var interop = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem").AsInterface<IGraphicsCaptureItemInterop>();
            var itemAbi = interop.CreateForWindow(hwnd, IidGraphicsCaptureItem);
            var item = GraphicsCaptureItem.FromAbi(itemAbi);
            Marshal.Release(itemAbi);
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(d3d, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var gate = new object();
            var running = true;
            pool.FrameArrived += (p, _) =>
            {
                using var frame = p.TryGetNextFrame();
                if (frame is null) return;
                lock (gate)
                {
                    if (!running) return;
                    var at = clock.Elapsed.TotalMilliseconds;
                    try { using var bmp = Read(device, context, frame.Surface); if (bmp is not null) seen.Add((at, look(bmp))); }
                    catch { /* a frame that could not be read */ }
                }
            };
            session.StartCapture();
            Thread.Sleep(ms);
            lock (gate) running = false;
            return seen;
        }
        catch { return seen; }
        finally
        {
            if (inspectable != IntPtr.Zero) Marshal.Release(inspectable);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (device != IntPtr.Zero) Marshal.Release(device);
        }
    }

    /// <summary>The frame's pixels, copied through a texture the processor can read.</summary>
    private static System.Drawing.Bitmap? Read(IntPtr device, IntPtr context, IDirect3DSurface surface)
    {
        var access = ((IWinRTObject)surface).NativeObject.AsInterface<IDirect3DDxgiInterfaceAccess>();
        var texture = access.GetInterface(IidTexture2D);
        IntPtr staging = IntPtr.Zero;
        try
        {
            // ID3D11Texture2D::GetDesc (10), ID3D11Device::CreateTexture2D (5), ID3D11DeviceContext::CopyResource (47),
            // Map (14) and Unmap (15): their places in the interfaces' tables.
            Texture2DDesc desc;
            ((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, void>)Slot(texture, 10))(texture, &desc);
            desc.MipLevels = 1;
            desc.ArraySize = 1;
            desc.SampleCount = 1;
            desc.SampleQuality = 0;
            desc.Usage = 3;               // D3D11_USAGE_STAGING
            desc.BindFlags = 0;
            desc.CpuAccessFlags = 0x20000; // D3D11_CPU_ACCESS_READ
            desc.MiscFlags = 0;
            var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, IntPtr, IntPtr*, int>)Slot(device, 5))(device, &desc, IntPtr.Zero, &staging);
            if (hr < 0) return null;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Slot(context, 47))(context, staging, texture);
            Mapped mapped;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Mapped*, int>)Slot(context, 14))(context, staging, 0, 1 /* D3D11_MAP_READ */, 0, &mapped);
            if (hr < 0) return null;
            try
            {
                var w = (int)desc.Width;
                var h = (int)desc.Height;
                var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                for (var y = 0; y < h; y++)
                    Buffer.MemoryCopy((byte*)mapped.Data + y * mapped.RowPitch, (byte*)data.Scan0 + y * data.Stride, data.Stride, w * 4);
                bmp.UnlockBits(data);
                return bmp;
            }
            finally { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(context, 15))(context, staging, 0); }
        }
        finally
        {
            if (staging != IntPtr.Zero) Marshal.Release(staging);
            Marshal.Release(texture);
        }
    }

    private static IntPtr Slot(IntPtr com, int index) => (*(IntPtr**)com)[index];
}
