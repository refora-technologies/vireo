using System.Runtime.InteropServices;

namespace Vireo.Services;

/// <summary>
/// How loud each part of the sound is: 24 bands from 40 Hz to 14 kHz (spaced as the ear hears them), each the true loudness
/// of its band (the power of its frequencies averaged, in dB, 0 dB being a full-scale sine). The Now playing bars in Apps
/// are drawn from these. Pure, so it can be tested.
/// </summary>
public static class SoundBands
{
    public const int Count = 24;
    public const int Size = 2048;
    public const double Low = 40, High = 14000;
    public const float Silent = -120f;

    private static readonly float[] s_window = MakeWindow();

    private static float[] MakeWindow()
    {
        var w = new float[Size];
        for (var i = 0; i < Size; i++) w[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Size - 1)));
        return w;
    }

    /// <summary>The band edges in Hz (Count + 1 of them).</summary>
    public static double Edge(int i) => Low * Math.Pow(High / Low, (double)i / Count);

    /// <summary>
    /// The bands of the last <see cref="Size"/> samples (mono, -1..1) at <paramref name="rate"/> samples a second. Fewer
    /// samples are padded with silence.
    /// </summary>
    public static float[] Analyse(ReadOnlySpan<float> samples, int rate)
    {
        var re = new double[Size];
        var im = new double[Size];
        var n = Math.Min(Size, samples.Length);
        var from = samples.Length - n;
        double wsum = 0;
        for (var i = 0; i < Size; i++) wsum += s_window[i];
        for (var i = 0; i < n; i++) re[Size - n + i] = samples[from + i] * s_window[Size - n + i];
        Fft(re, im);
        var bands = new float[Count];
        var hz = (double)rate / Size;
        for (var b = 0; b < Count; b++)
        {
            var lo = Math.Max(1, (int)Math.Floor(Edge(b) / hz));
            var hi = Math.Max(lo, Math.Min(Size / 2 - 1, (int)Math.Floor(Edge(b + 1) / hz)));
            double p = 0;
            for (var k = lo; k <= hi; k++)
            {
                var amp = 2 * Math.Sqrt(re[k] * re[k] + im[k] * im[k]) / wsum; // a full-scale sine reads 1
                p += amp * amp;
            }
            p /= hi - lo + 1;
            bands[b] = p <= 1e-12 ? Silent : (float)Math.Max(Silent, 10 * Math.Log10(p));
        }
        return bands;
    }

    /// <summary>In-place radix-2 FFT (the length is a power of two).</summary>
    private static void Fft(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var ang = -2 * Math.PI / len;
            double wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (var i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
    }
}

/// <summary>
/// Listens to Vireo's own sound, and only to it: Windows' process loopback (Windows 11, and Windows 10 from build 20348)
/// captures what one process tree plays, here the page engine that plays the tab. The sound is never kept or sent anywhere:
/// each moment becomes the 24 band levels (<see cref="SoundBands"/>), about 30 times a second, and is gone. Runs on a thread
/// of its own in the multithreaded apartment. Without process loopback (older Windows) it says so and does nothing.
/// </summary>
internal sealed class SoundMeter : IDisposable
{
    private const int Rate = 48000, Channels = 2;
    private readonly Thread _thread;
    private readonly uint _target;
    private readonly Action<float[]> _levels;
    private readonly ManualResetEventSlim _stop = new();
    private volatile bool _failed;

    /// <summary>Whether this Windows can capture one process's sound.</summary>
    public static bool Supported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) && IntPtr.Size == 8;

    /// <summary>The page engine process listened to.</summary>
    public uint Target => _target;

    /// <summary>Capturing could not start (or stopped by itself): no levels will come.</summary>
    public bool Failed => _failed;

    /// <summary>Why the last meter could not listen (for the self-test's report); null when it could.</summary>
    public static string? LastError { get; private set; }

    /// <summary>Starts listening to <paramref name="processId"/>'s tree; <paramref name="levels"/> is called on the meter's thread.</summary>
    public SoundMeter(uint processId, Action<float[]> levels)
    {
        _target = processId;
        _levels = levels;
        _thread = new Thread(Run) { IsBackground = true, Name = "Vireo sound meter" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Dispose()
    {
        _stop.Set();
        if (Thread.CurrentThread != _thread) _thread.Join(1000);
    }

    private void Run()
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        using var ready = new AutoResetEvent(false);
        var format = IntPtr.Zero;
        try
        {
            client = Activate(_target);
            if (client is null) { _failed = true; LastError ??= "not activated"; return; }
            format = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormat>());
            Marshal.StructureToPtr(new WaveFormat
            {
                wFormatTag = 3, // IEEE float
                nChannels = Channels,
                nSamplesPerSec = Rate,
                wBitsPerSample = 32,
                nBlockAlign = Channels * 4,
                nAvgBytesPerSec = Rate * Channels * 4,
                cbSize = 0,
            }, format, false);
            const uint flags = 0x00020000 /* LOOPBACK */ | 0x00040000 /* EVENTCALLBACK */ | 0x80000000 /* AUTOCONVERTPCM */ | 0x08000000 /* SRC_DEFAULT_QUALITY */;
            Marshal.ThrowExceptionForHR(client.Initialize(0, flags, 200_000, 0, format, IntPtr.Zero));
            Marshal.ThrowExceptionForHR(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
            var iid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out var service));
            capture = (IAudioCaptureClient)service;
            Marshal.ThrowExceptionForHR(client.Start());

            var ring = new float[SoundBands.Size];
            var filled = 0;
            var sinceSent = 0;
            var handles = new WaitHandle[] { ready, _stop.WaitHandle };
            var quietSince = Environment.TickCount64;
            while (!_stop.IsSet)
            {
                // Event-driven while sound comes; without any for a while (paused), it still wakes to send silence.
                var which = WaitHandle.WaitAny(handles, 100);
                if (which == 1) break;
                var got = false;
                while (capture.GetNextPacketSize(out var size) == 0 && size > 0)
                {
                    if (capture.GetBuffer(out var data, out var frames, out var bufFlags, out _, out _) != 0) break;
                    var silent = (bufFlags & 0x2) != 0;
                    unsafe
                    {
                        var p = (float*)data;
                        for (var f = 0; f < frames; f++)
                        {
                            var v = silent ? 0f : (p[f * Channels] + p[f * Channels + 1]) * 0.5f;
                            ring[filled % SoundBands.Size] = v;
                            filled++;
                        }
                    }
                    capture.ReleaseBuffer(frames);
                    sinceSent += (int)frames;
                    got = true;
                }
                if (got) quietSince = Environment.TickCount64;
                else if (Environment.TickCount64 - quietSince > 150) { Array.Clear(ring); sinceSent = Rate; } // nothing playing
                if (sinceSent < Rate / 30) continue;
                sinceSent = 0;
                // The newest 2048 samples, oldest first.
                var ordered = new float[SoundBands.Size];
                var start = filled % SoundBands.Size;
                for (var i = 0; i < SoundBands.Size; i++) ordered[i] = ring[(start + i) % SoundBands.Size];
                try { _levels(SoundBands.Analyse(ordered, Rate)); } catch { /* the listener's fault */ }
            }
            client.Stop();
        }
        catch (Exception e)
        {
            // Not an error of Vireo's (no sound device, Windows refused): the bars simply rest. Kept for the self-test's report.
            _failed = true;
            LastError = $"{e.GetType().Name} 0x{e.HResult:X8}";
        }
        finally
        {
            if (capture is not null) try { Marshal.ReleaseComObject(capture); } catch { }
            if (client is not null) try { Marshal.ReleaseComObject(client); } catch { }
            if (format != IntPtr.Zero) Marshal.FreeHGlobal(format);
        }
    }

    /// <summary>An audio client for the sound of <paramref name="pid"/> and the processes under it; null when Windows refuses.</summary>
    private static IAudioClient? Activate(uint pid)
    {
        if (!Supported) return null;
        var parameters = new ActivationParams { ActivationType = 1 /* PROCESS_LOOPBACK */, TargetProcessId = pid, ProcessLoopbackMode = 0 /* include tree */ };
        var size = Marshal.SizeOf<ActivationParams>();
        var blob = Marshal.AllocHGlobal(size);
        var variant = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariantBlob>());
        try
        {
            Marshal.StructureToPtr(parameters, blob, false);
            Marshal.StructureToPtr(new PropVariantBlob { vt = 65 /* VT_BLOB */, cbSize = (uint)size, pBlobData = blob }, variant, false);
            var done = new Completion();
            var iid = typeof(IAudioClient).GUID;
            ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, variant, done, out var operation);
            if (!done.Done.Wait(3000)) { LastError = "no answer"; return null; }
            operation.GetActivateResult(out var hr, out var unknown);
            Marshal.ReleaseComObject(operation);
            if (hr != 0 || unknown is null) { LastError = $"activation 0x{hr:X8}"; return null; }
            return (IAudioClient)unknown;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(blob);
        }
    }

    // ---- Windows' audio interfaces ----

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath, ref Guid riid,
        IntPtr activationParams, IActivateAudioInterfaceCompletionHandler completionHandler, out IActivateAudioInterfaceAsyncOperation activationOperation);

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParams
    {
        public int ActivationType;
        public uint TargetProcessId;
        public int ProcessLoopbackMode;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariantBlob
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint cbSize;
        [FieldOffset(16)] public IntPtr pBlobData;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    /// <summary>Told when Windows has made the audio client (on a thread of Windows' own).</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Completion : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Done = new();
        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation) { Done.Set(); return 0; }
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgileObject { }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig] int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
