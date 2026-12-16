using System.IO;
using System.Diagnostics;
using System.Windows.Threading;

namespace Vireo.Services;

/// <summary>
/// Notes what the window's thread is busy with, cheaply: a fixed ring of "started X" / "finished X" marks. When the window
/// stops answering, the marks that were started and not finished say what it was doing.
/// </summary>
public static class Breadcrumbs
{
    private const int Size = 64;
    private static readonly (long At, string What, bool Start)[] Ring = new (long, string, bool)[Size];
    private static int _next;

    public readonly struct Mark(string what) : IDisposable
    {
        public void Dispose() => Add(what, false);
    }

    /// <summary><c>using var _ = Breadcrumbs.Scope("loading a page")</c> marks the start now and the end when the block is left.</summary>
    public static Mark Scope(string what)
    {
        Add(what, true);
        return new Mark(what);
    }

    private static void Add(string what, bool start)
    {
        var i = Interlocked.Increment(ref _next) % Size;
        Ring[i] = (Stopwatch.GetTimestamp(), what, start);
    }

    /// <summary>What was started and has not finished, oldest first, with how long ago it started.</summary>
    public static List<string> Open()
    {
        var snapshot = new List<(long At, string What, bool Start)>();
        var end = Volatile.Read(ref _next);
        for (var k = end - Size + 1; k <= end; k++)
        {
            var e = Ring[((k % Size) + Size) % Size];
            if (e.What is not null) snapshot.Add(e);
        }
        snapshot.Sort((a, b) => a.At.CompareTo(b.At));
        var open = new List<(long At, string What)>();
        foreach (var e in snapshot)
        {
            if (e.Start) open.Add((e.At, e.What));
            else { var i = open.FindLastIndex(o => o.What == e.What); if (i >= 0) open.RemoveAt(i); }
        }
        var now = Stopwatch.GetTimestamp();
        return [.. open.Select(o => $"{o.What} ({(now - o.At) * 1000 / Stopwatch.Frequency} ms ago)")];
    }
}

/// <summary>
/// Watches the window's thread from another thread. A window that does not answer for a moment feels stuck; one that does not
/// answer for seconds is "Not responding". Every stall is measured, and long ones are written to the log with what the thread was doing.
/// </summary>
public sealed class UiWatchdog : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly Thread _thread;
    private volatile bool _stop;
    private readonly object _lock = new();
    private readonly List<(DateTime At, double Ms, string Doing)> _stalls = [];

    /// <summary>A delay this long is reported (the eye notices about a tenth of a second; Windows says "Not responding" at five seconds).</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromMilliseconds(700);
    public double WorstMs { get; private set; }

    /// <summary>The window's thread as Windows numbers it (for <see cref="WaitChain"/>); 0 when unknown.</summary>
    private readonly int _uiThreadId;

    public UiWatchdog(Dispatcher ui)
    {
        _ui = ui;
        try { _uiThreadId = ui.CheckAccess() ? WaitChain.GetCurrentThreadId() : ui.Invoke(WaitChain.GetCurrentThreadId); } catch { /* unknown: no wait chain */ }
        _thread = new Thread(Run) { IsBackground = true, Name = "Vireo UI watchdog", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public IReadOnlyList<(DateTime At, double Ms, string Doing)> Stalls { get { lock (_lock) return [.. _stalls]; } }
    public void Reset() { lock (_lock) { _stalls.Clear(); WorstMs = 0; } }

    private void Run()
    {
        while (!_stop)
        {
            Thread.Sleep(200);
            var answered = new ManualResetEventSlim();
            var asked = Stopwatch.StartNew();
            // Input priority: the same level as a click. If this waits, so would the person.
            _ui.BeginInvoke(DispatcherPriority.Input, () => answered.Set());
            string? doing = null;
            if (!answered.Wait(StallLimit))
            {
                doing = string.Join(" > ", Breadcrumbs.Open().TakeLast(4));
                // What the thread waits for, as Windows sees it: taken now, while it is still stuck, and again once it has
                // been stuck two seconds (a long stall's cause, rather than a short one's on its way to it).
                var waits = _uiThreadId != 0 ? WaitChain.Describe(_uiThreadId) : "";
                // Taken now, while the thread is still stuck (after it answers, its stack shows nothing).
                CaptureStacksIfAsked((doing.Length > 0 ? doing : "(nothing marked)") + (waits.Length > 0 ? " | waits for: " + waits : ""), asked.Elapsed.TotalMilliseconds);
                var again = true;
                while (!_stop && !answered.Wait(250))
                    if (again && asked.Elapsed.TotalMilliseconds > 2000)
                    {
                        again = false;
                        if (_uiThreadId != 0 && WaitChain.Describe(_uiThreadId) is { Length: > 0 } later) waits = later;
                        // Still stuck after two seconds: where exactly, written to stalls.log (this computer only).
                        WriteStuckStack(doing, asked.Elapsed.TotalMilliseconds);
                    }
                if (waits.Length > 0) doing = (doing.Length > 0 ? doing : "(nothing marked)") + " | waits for: " + waits;
            }
            var ms = asked.Elapsed.TotalMilliseconds;
            lock (_lock)
            {
                if (ms > WorstMs) WorstMs = ms;
                if (doing is not null)
                {
                    _stalls.Add((DateTime.Now, ms, doing.Length > 0 ? doing : "(nothing marked)"));
                    if (_stalls.Count > 200) _stalls.RemoveAt(0);
                }
            }
            if (doing is not null && ms > 2000) App.Log("Not responding", new TimeoutException($"The window did not answer for {ms / 1000:0.0} s while: {doing}"));
        }
    }

    // ---- For developers: where exactly the window's thread was stuck ----

    private Process? _capture;
    private DateTime _lastCapture;

    /// <summary>
    /// With VIREO_STALL_STACKS set to the path of dotnet-stack.exe, a stall writes every thread's stack (taken while it is still
    /// stuck) to stalls.log beside the crash log. Never on for people using Vireo: the variable is only set by a developer.
    /// </summary>
    /// <summary>The least time between two stack captures (each one pauses Vireo for a moment). A test of stalls makes it shorter.</summary>
    internal static TimeSpan StacksGap { get; set; } = TimeSpan.FromSeconds(20);

    private void CaptureStacksIfAsked(string? doing, double msSoFar)
    {
        if (doing is null || Environment.GetEnvironmentVariable("VIREO_STALL_STACKS") is not { Length: > 0 } tool || !File.Exists(tool)) return;
        if (_capture is { HasExited: false } || DateTime.Now - _lastCapture < StacksGap) return;
        _lastCapture = DateTime.Now;
        try
        {
            var log = Path.Combine(Path.GetDirectoryName(App.CrashLogPath)!, "stalls.log");
            var psi = new ProcessStartInfo(tool, $"report -p {Environment.ProcessId}") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            _capture = Process.Start(psi);
            var started = DateTime.Now;
            _ = Task.Run(async () =>
            {
                var text = await _capture!.StandardOutput.ReadToEndAsync();
                File.AppendAllText(log, $"===== {started:yyyy-MM-dd HH:mm:ss} stall ({msSoFar:0} ms when taken) while: {doing}{Environment.NewLine}{text}{Environment.NewLine}");
            });
        }
        catch { /* a missing or broken tool only means no stack */ }
    }

    private DateTime _lastStuckStack = DateTime.MinValue;

    /// <summary>The least time between two of these (each one reads a snapshot of Vireo's memory for a moment).</summary>
    internal static TimeSpan StuckStackGap { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// A long stall (two seconds and more): the window thread's call stack, read from a snapshot of Vireo's own process
    /// (Windows' process snapshot: Vireo carries on meanwhile), goes to stalls.log beside the crash log, so the next one says
    /// exactly what it waited on. Method names only: no addresses, titles or page content. At most once in ten minutes.
    /// </summary>
    private void WriteStuckStack(string? doing, double msSoFar)
    {
        if (_uiThreadId == 0 || DateTime.Now - _lastStuckStack < StuckStackGap) return;
        _lastStuckStack = DateTime.Now;
        try
        {
            var lines = new List<string>();
            using (var target = Microsoft.Diagnostics.Runtime.DataTarget.CreateSnapshotAndAttach(Environment.ProcessId))
            {
                var runtime = target.ClrVersions[0].CreateRuntime();
                var thread = runtime.Threads.FirstOrDefault(t => t.OSThreadId == (uint)_uiThreadId);
                if (thread is null) return;
                foreach (var frame in thread.EnumerateStackTrace().Take(60))
                    lines.Add("  " + (frame.Method?.Signature ?? $"[{frame.Kind}]"));
            }
            var log = Path.Combine(Path.GetDirectoryName(App.CrashLogPath)!, "stalls.log");
            File.AppendAllText(log, $"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} the window stuck {msSoFar:0} ms so far, while: {doing}{Environment.NewLine}"
                + string.Join(Environment.NewLine, lines) + Environment.NewLine + Environment.NewLine);
            TrimLog(log);
        }
        catch (Exception e) { App.Log("Reading where the window was stuck", e); }
    }

    /// <summary>stalls.log stays small: past 2 MB only its newer half is kept.</summary>
    private static void TrimLog(string log)
    {
        try
        {
            var info = new FileInfo(log);
            if (!info.Exists || info.Length < 2 * 1024 * 1024) return;
            var text = File.ReadAllText(log);
            File.WriteAllText(log, text[(text.Length / 2)..]);
        }
        catch (IOException) { /* next time */ }
    }

    /// <summary>For the self-test: the stuck-stack writer, run now from the watchdog's side.</summary>
    internal void WriteStuckStackForTest() { _lastStuckStack = DateTime.MinValue; WriteStuckStack("a test", 0); }

    public void Dispose() => _stop = true;
}
