using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Spectra.Services;

/// <summary>
/// What Spectra's sound is called in Windows' volume mixer: "Spectra", or "Spectra – YouTube" while only an app window plays.
/// Pure, so it can be tested.
/// </summary>
public static class AudioNaming
{
    public const string Name = "Spectra";

    /// <summary>
    /// The name for Spectra's audio sessions. <paramref name="playingApps"/> are the names of the app windows playing sound now,
    /// <paramref name="browserPlaying"/> whether a browser tab plays too. The page engine plays every tab and app through one
    /// process (one session), so a name of its own is only true while exactly one app window is the one playing.
    /// </summary>
    public static string Label(IEnumerable<string> playingApps, bool browserPlaying)
    {
        var apps = playingApps.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return !browserPlaying && apps.Count == 1 ? $"{Name} – {Shorten(apps[0])}" : Name;
    }

    private static string Shorten(string s) => s.Length > 40 ? s[..39] + "…" : s;

    /// <summary>
    /// Every process in the trees under <paramref name="roots"/> (the page engine's browser process and its helpers: renderers,
    /// the GPU process, the audio service that actually plays the sound). <paramref name="parents"/> maps a process to its parent.
    /// </summary>
    public static HashSet<uint> Tree(IEnumerable<uint> roots, IReadOnlyDictionary<uint, uint> parents)
    {
        var all = new HashSet<uint>(roots.Where(r => r != 0));
        // Children of each parent, once; a process id reused by Windows can point at a parent that is gone: the loop stops anyway.
        var children = new Dictionary<uint, List<uint>>();
        foreach (var (child, parent) in parents)
        {
            if (child == parent) continue;
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = [];
            list.Add(child);
        }
        var queue = new Queue<uint>(all);
        while (queue.Count > 0)
            if (children.TryGetValue(queue.Dequeue(), out var kids))
                foreach (var k in kids)
                    if (all.Add(k)) queue.Enqueue(k);
        return all;
    }
}

/// <summary>One audio session as Windows has it (for the self-test and the report).</summary>
public sealed record AudioSessionInfo(uint ProcessId, string DisplayName, string IconPath, bool Capture, int State, string Device);

/// <summary>
/// Spectra's sound in Windows: the page engine (msedgewebview2.exe) plays it, so Windows' volume mixer and audio-routing apps
/// showed "Microsoft Edge WebView2" / "MSEDGEWEBVIEW2". This finds the audio sessions of Spectra's own engine processes on every
/// output and input device (WASAPI: IAudioSessionManager2) and gives them Spectra's name and icon
/// (IAudioSessionControl::SetDisplayName / SetIconPath), again whenever a new session appears (IAudioSessionNotification) or a
/// device is added. Everything runs on one thread of its own in the multithreaded apartment, which session notifications need.
/// </summary>
internal sealed class AudioSessions : IDisposable
{
    private readonly BlockingCollection<Action> _work = [];
    private readonly Thread _thread;
    private readonly Dictionary<string, Endpoint> _endpoints = new(StringComparer.Ordinal);
    private IMMDeviceEnumerator? _devices;
    private DeviceWatcher? _deviceWatcher;
    private uint[] _roots = [];
    private string _name = AudioNaming.Name;
    private string _icon = "";
    private int _pending;
    private volatile bool _disposed;

    /// <summary>Sessions renamed since Spectra started (for the self-test).</summary>
    public int Renamed { get; private set; }

    public AudioSessions()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Spectra audio sessions" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>The engine's processes (any of them: the rest of its tree is found), and the name and icon its sessions get.</summary>
    public void Update(IEnumerable<uint> engineProcesses, string name, string iconPath)
    {
        var roots = engineProcesses.ToArray();
        Post(() => { _roots = roots; _name = name; _icon = iconPath; ApplySoon(); });
    }

    /// <summary>Applies again (a session may have appeared that no notification told of).</summary>
    public void Refresh() => Post(ApplySoon);

    /// <summary>Spectra's sessions as Windows has them now (read only).</summary>
    public Task<List<AudioSessionInfo>> ReadAsync()
    {
        var done = new TaskCompletionSource<List<AudioSessionInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { done.TrySetResult(Read(onlyOurs: true)); }
            catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task;
    }

    private void Post(Action a)
    {
        if (_disposed) return;
        try { _work.Add(a); } catch (InvalidOperationException) { /* closing */ }
    }

    private void Run()
    {
        try { _devices = (IMMDeviceEnumerator)new MMDeviceEnumerator(); }
        catch (Exception e) { App.Log("Audio sessions: no audio devices", e); }
        if (_devices is not null)
        {
            _deviceWatcher = new DeviceWatcher(() => Post(() => { SyncEndpoints(); ApplySoon(); }));
            try { _devices.RegisterEndpointNotificationCallback(_deviceWatcher); } catch { _deviceWatcher = null; }
        }
        foreach (var a in _work.GetConsumingEnumerable())
        {
            try { a(); }
            catch (Exception e) { App.Log("Audio sessions", e); }
        }
        // Closing: let go of every notification.
        foreach (var ep in _endpoints.Values) ep.Dispose();
        _endpoints.Clear();
        if (_devices is not null && _deviceWatcher is not null) { try { _devices.UnregisterEndpointNotificationCallback(_deviceWatcher); } catch { } }
    }

    /// <summary>A burst of new sessions (a page starting several sounds at once) is handled once, a moment later.</summary>
    private void ApplySoon()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        _ = Task.Delay(150).ContinueWith(_ => Post(() => { Interlocked.Exchange(ref _pending, 0); Apply(); }));
    }

    private void Apply()
    {
        if (_devices is null || _roots.Length == 0) return;
        SyncEndpoints();
        var ours = AudioNaming.Tree(_roots, ProcessParents());
        var empty = Guid.Empty;
        foreach (var ep in _endpoints.Values)
        {
            foreach (var (ctl, pid) in ep.Sessions())
            {
                try
                {
                    if (!ours.Contains(pid)) continue;
                    if (ctl.GetDisplayName(out var shown) != 0 || shown != _name) { ctl.SetDisplayName(_name, ref empty); Renamed++; }
                    if (_icon.Length > 0 && (ctl.GetIconPath(out var icon) != 0 || !string.Equals(icon, _icon, StringComparison.OrdinalIgnoreCase))) ctl.SetIconPath(_icon, ref empty);
                }
                catch { /* the session ended meanwhile */ }
                finally { Marshal.ReleaseComObject(ctl); }
            }
        }
    }

    private List<AudioSessionInfo> Read(bool onlyOurs)
    {
        var list = new List<AudioSessionInfo>();
        if (_devices is null) return list;
        SyncEndpoints();
        var ours = AudioNaming.Tree(_roots, ProcessParents());
        foreach (var ep in _endpoints.Values)
            foreach (var (ctl, pid) in ep.Sessions())
            {
                try
                {
                    if (onlyOurs && !ours.Contains(pid)) continue;
                    ctl.GetDisplayName(out var name);
                    ctl.GetIconPath(out var icon);
                    ctl.GetState(out var state);
                    list.Add(new AudioSessionInfo(pid, name ?? "", icon ?? "", ep.Capture, state, ep.Id));
                }
                catch { }
                finally { Marshal.ReleaseComObject(ctl); }
            }
        return list;
    }

    /// <summary>The active output and input devices, each with its session manager and a watch for new sessions.</summary>
    private void SyncEndpoints()
    {
        if (_devices is null) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var capture in new[] { false, true })
        {
            if (_devices.EnumAudioEndpoints(capture ? 1 : 0, 1 /* DEVICE_STATE_ACTIVE */, out var collection) != 0 || collection is null) continue;
            try
            {
                collection.GetCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var device) != 0 || device is null) continue;
                    try
                    {
                        if (device.GetId(out var id) != 0 || id is null) continue;
                        seen.Add(id);
                        if (_endpoints.ContainsKey(id)) continue;
                        var iid = typeof(IAudioSessionManager2).GUID;
                        if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) != 0 || o is not IAudioSessionManager2 manager) continue;
                        _endpoints[id] = new Endpoint(id, capture, manager, () => Post(ApplySoon));
                    }
                    finally { Marshal.ReleaseComObject(device); }
                }
            }
            finally { Marshal.ReleaseComObject(collection); }
        }
        foreach (var gone in _endpoints.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _endpoints[gone].Dispose();
            _endpoints.Remove(gone);
        }
    }

    /// <summary>Every process's parent (one snapshot of the process list).</summary>
    private static Dictionary<uint, uint> ProcessParents()
    {
        var map = new Dictionary<uint, uint>();
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            for (var ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e)) map[e.th32ProcessID] = e.th32ParentProcessID;
        }
        finally { CloseHandle(snap); }
        return map;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _work.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    // ---- One device ----

    private sealed class Endpoint : IDisposable
    {
        public string Id { get; }
        public bool Capture { get; }
        private readonly IAudioSessionManager2 _manager;
        private readonly SessionWatcher _watcher;
        private bool _registered;

        public Endpoint(string id, bool capture, IAudioSessionManager2 manager, Action onNew)
        {
            Id = id;
            Capture = capture;
            _manager = manager;
            _watcher = new SessionWatcher(onNew);
            // Windows only starts sending new-session notices once the sessions have been listed at least once.
            try { if (_manager.GetSessionEnumerator(out var first) == 0 && first is not null) Marshal.ReleaseComObject(first); } catch { }
            try { _registered = _manager.RegisterSessionNotification(_watcher) == 0; } catch { }
        }

        /// <summary>The device's sessions with their process ids (the caller releases each control).</summary>
        public IEnumerable<(IAudioSessionControl2 Control, uint Pid)> Sessions()
        {
            var list = new List<(IAudioSessionControl2, uint)>();
            if (_manager.GetSessionEnumerator(out var sessions) != 0 || sessions is null) return list;
            try
            {
                sessions.GetCount(out var n);
                for (var i = 0; i < n; i++)
                {
                    if (sessions.GetSession(i, out var s) != 0 || s is null) continue;
                    if (s is IAudioSessionControl2 c2 && c2.GetProcessId(out var pid) is 0 or 0x0889000D /* AUDCLNT_S_NO_SINGLE_PROCESS */) list.Add((c2, pid));
                    else Marshal.ReleaseComObject(s);
                }
            }
            finally { Marshal.ReleaseComObject(sessions); }
            return list;
        }

        public void Dispose()
        {
            try { if (_registered) _manager.UnregisterSessionNotification(_watcher); } catch { }
            try { Marshal.ReleaseComObject(_manager); } catch { }
        }
    }

    [ComVisible(true)]
    private sealed class SessionWatcher(Action onNew) : IAudioSessionNotification
    {
        public int OnSessionCreated(IAudioSessionControl newSession) { onNew(); return 0; }
    }

    [ComVisible(true)]
    private sealed class DeviceWatcher(Action changed) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string id, uint state) { changed(); return 0; }
        public int OnDeviceAdded(string id) { changed(); return 0; }
        public int OnDeviceRemoved(string id) { changed(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, string id) => 0;
        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;
    }

    // ---- Windows' audio interfaces (Core Audio, mmdeviceapi.h and audiopolicy.h) ----

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey { public Guid fmtid; public uint pid; }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, uint newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string defaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PropertyKey key);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification notification);
        [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification notification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionNotification
    {
        [PreserveSig] int OnSessionCreated(IAudioSessionControl newSession);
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
}
