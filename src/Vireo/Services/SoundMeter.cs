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
/// The fallback for the bars, when the playing page cannot measure its own sound (protected music, a media file from
/// another site): how loud Vireo's page engine plays, as Windows' volume mixer shows it (each app's peak meter). This
/// only reads a meter Windows keeps anyway; nothing is recorded, so Windows shows no microphone sign (process loopback
/// capture, used before, counted as recording and did). Loudness only, no pitch: low bands follow it slowly, high bands
/// quickly, so the bars still move like music.
/// </summary>
internal sealed class SoundMeter : IDisposable
{
    private readonly uint _root;
    private readonly Action<float[]> _levels;
    private readonly Thread _thread;
    private volatile bool _stop;
    private readonly float[] _smooth = new float[SoundBands.Count];

    /// <summary>Why it could not read the meter, if it could not (kept quiet: the bars then rest).</summary>
    internal static string? LastError { get; private set; }

    internal SoundMeter(uint browserProcessId, Action<float[]> levels)
    {
        _root = browserProcessId;
        _levels = levels;
        Array.Fill(_smooth, SoundBands.Silent);
        _thread = new Thread(Run) { IsBackground = true, Name = "Vireo sound meter" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public void Dispose() => _stop = true;

    /// <summary>
    /// The 24 band levels from one loudness reading (0 to 1, as Windows gives it): each band eases toward it at its own pace,
    /// slow for the lows, quick for the highs. <paramref name="smooth"/> carries each band's last value.
    /// </summary>
    internal static float[] Spread(float peak, float[] smooth)
    {
        var db = peak <= 0 ? SoundBands.Silent : Math.Max(SoundBands.Silent, 20f * MathF.Log10(peak));
        var out_ = new float[smooth.Length];
        for (var i = 0; i < smooth.Length; i++)
        {
            var pace = .12f + .8f * i / Math.Max(1, smooth.Length - 1);
            smooth[i] = smooth[i] <= SoundBands.Silent + .5f ? db : smooth[i] + pace * (db - smooth[i]);
            out_[i] = smooth[i];
        }
        return out_;
    }

    private void Run()
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
            enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device);
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o);
            var manager = (IAudioSessionManager2)o;
            List<IAudioMeterInformation> meters = [];
            var found = DateTime.MinValue;
            while (!_stop)
            {
                // The page engine's sessions (its audio runs in a child process of the browser process), looked for again
                // every 2 seconds (a new song, a new device).
                if ((DateTime.UtcNow - found).TotalSeconds > 2)
                {
                    found = DateTime.UtcNow;
                    meters = Sessions(manager, Family(_root));
                }
                var peak = 0f;
                foreach (var m in meters)
                    try { m.GetPeakValue(out var p); peak = Math.Max(peak, p); } catch { /* the session ended */ }
                _levels(Spread(peak, _smooth));
                Thread.Sleep(33);
            }
        }
        catch (Exception e) { LastError = e.Message; }
    }

    private static List<IAudioMeterInformation> Sessions(IAudioSessionManager2 manager, HashSet<uint> pids)
    {
        var list = new List<IAudioMeterInformation>();
        manager.GetSessionEnumerator(out var sessions);
        sessions.GetCount(out var n);
        for (var i = 0; i < n; i++)
        {
            sessions.GetSession(i, out var control);
            if (control is IAudioSessionControl2 c2 && c2.GetProcessId(out var pid) >= 0 && pids.Contains(pid) && control is IAudioMeterInformation meter)
                list.Add(meter);
        }
        return list;
    }

    /// <summary>The process and every process it started, and theirs.</summary>
    internal static HashSet<uint> Family(uint root)
    {
        var parent = new Dictionary<uint, uint>();
        var snap = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return [root];
        try
        {
            var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            for (var ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e)) parent[e.th32ProcessID] = e.th32ParentProcessID;
        }
        finally { CloseHandle(snap); }
        return Descendants(root, parent);
    }

    /// <summary>The root and its descendants in a child-to-parent map.</summary>
    internal static HashSet<uint> Descendants(uint root, IReadOnlyDictionary<uint, uint> parentOf)
    {
        var family = new HashSet<uint> { root };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var (child, parent) in parentOf)
                if (family.Contains(parent) && child != parent && family.Add(child)) grew = true;
        }
        return family;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(ref Guid param, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
