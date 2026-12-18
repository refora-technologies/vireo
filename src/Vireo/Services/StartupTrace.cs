using System.Diagnostics;
using System.IO;

namespace Vireo.Services;

/// <summary>
/// When each part of starting took place, counted from the moment Windows started the process: for finding what keeps the
/// window empty. Only with VIREO_TRACE_STARTUP=1 (tests); otherwise it does nothing.
/// </summary>
internal static class StartupTrace
{
    private static readonly bool On = Environment.GetEnvironmentVariable("VIREO_TRACE_STARTUP") == "1";
    private static readonly List<string> Lines = [];
    private static readonly DateTime Started = Process.GetCurrentProcess().StartTime;

    public static void Mark(string what)
    {
        if (!On) return;
        lock (Lines) Lines.Add($"{(DateTime.Now - Started).TotalMilliseconds,7:0} ms  [{Environment.CurrentManagedThreadId,2}]  {what}");
    }

    public static void Write(string folder)
    {
        if (!On) return;
        try { lock (Lines) File.WriteAllLines(Path.Combine(folder, "startup-trace.txt"), Lines); } catch { /* a test aid only */ }
    }
}
