using System.IO;
using System.Runtime.CompilerServices;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>A long stall writes where the window's thread was stuck (stalls.log), so the next real one names its cause.</summary>
    private async Task RunStuckStackStepsAsync()
    {
        if (w.Watchdog is null) { Console.WriteLine("SKIP  stuck stack (no watchdog)"); return; }
        var log = Path.Combine(Path.GetDirectoryName(App.CrashLogPath)!, "stalls.log");
        var before = File.Exists(log) ? new FileInfo(log).Length : 0;
        var gap = UiWatchdog.StuckStackGap;
        UiWatchdog.StuckStackGap = TimeSpan.Zero;
        try
        {
            await Task.Delay(300);
            HoldTheWindowForTest(3600);
            await Task.Delay(1500);
        }
        finally { UiWatchdog.StuckStackGap = gap; }
        // Reading the stuck thread's stack takes a few seconds on a slow computer: wait for it (up to 15 s).
        string Added() => File.Exists(log) ? File.ReadAllText(log)[(int)Math.Min(before, new FileInfo(log).Length)..] : "";
        await WaitFor(() => { try { return Added().Contains(nameof(HoldTheWindowForTest)); } catch (IOException) { return false; } }, 15000);
        var added = Added();
        Check("a long stall writes where the window was stuck", added.Contains(nameof(HoldTheWindowForTest)), added.Length > 300 ? added[..300] : added);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HoldTheWindowForTest(int ms) => Thread.Sleep(ms);
}
