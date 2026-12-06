using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vireo.Host;

/// <summary>
/// The pointer's place every 4 ms with an exact time, for reading how it moves (the hidden top bar: is it braking for a
/// site's button or thrown at the top). Windows' own move history is stamped with the system tick, which only advances every
/// 15.6 ms, too coarse to tell braking from speeding; a window's timer looks no more often than that either. Runs on a
/// thread of its own, and only while asked to (a window with its bar folded away, the pointer near its top); otherwise
/// it sleeps and costs nothing.
/// </summary>
internal sealed class PointerSampler : IDisposable
{
    public readonly record struct Place(double Ms, int X, int Y);

    private const int PeriodMs = 4;
    private const int KeepMs = 200;
    private static readonly Lazy<PointerSampler> s_shared = new(() => new PointerSampler());
    public static PointerSampler Shared => s_shared.Value;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Place[] _ring = new Place[KeepMs / PeriodMs + 16];
    private readonly object _lock = new();
    private readonly ManualResetEventSlim _wake = new(false);
    private int _next, _count;
    private long _wantedUntil; // ms on _clock
    private volatile bool _disposed;

    private PointerSampler()
    {
        new Thread(Run) { IsBackground = true, Name = "Vireo pointer sampler", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public double Now => _clock.Elapsed.TotalMilliseconds;

    /// <summary>Keeps sampling for the next while (called on every look of a window that needs it).</summary>
    public void Want(int forMs = 500)
    {
        Interlocked.Exchange(ref _wantedUntil, (long)Now + forMs);
        _wake.Set();
    }

    /// <summary>The places of the last ms, oldest first.</summary>
    public List<Place> Recent(double ms)
    {
        var from = Now - ms;
        var list = new List<Place>(_count);
        lock (_lock)
        {
            for (var i = 0; i < _count; i++)
            {
                var p = _ring[(_next - _count + i + _ring.Length) % _ring.Length];
                if (p.Ms >= from) list.Add(p);
            }
        }
        return list;
    }

    private void Run()
    {
        // A high-resolution waitable timer keeps a steady 4 ms without raising the whole system's timer resolution.
        var timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /* HIGH_RESOLUTION */, 0x1F0003 /* TIMER_ALL_ACCESS */);
        try
        {
            while (!_disposed)
            {
                if (Now > Interlocked.Read(ref _wantedUntil))
                {
                    lock (_lock) _count = 0; // a stale past would read as a jump
                    _wake.Reset();
                    _wake.Wait(1000);
                    continue;
                }
                if (Win32.GetCursorPos(out var c))
                    lock (_lock)
                    {
                        _ring[_next] = new Place(Now, c.X, c.Y);
                        _next = (_next + 1) % _ring.Length;
                        if (_count < _ring.Length) _count++;
                    }
                if (timer != IntPtr.Zero)
                {
                    var due = -(long)PeriodMs * 10_000; // relative, in 100 ns
                    if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(timer, 50);
                    else Thread.Sleep(1);
                }
                else Thread.Sleep(1);
            }
        }
        finally { if (timer != IntPtr.Zero) CloseHandle(timer); }
    }

    public void Dispose() { _disposed = true; _wake.Set(); }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr completion, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
