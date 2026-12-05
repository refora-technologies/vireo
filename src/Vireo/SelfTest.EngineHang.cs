using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Vireo.Models;

namespace Vireo;

internal sealed partial class SelfTest
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);

    /// <summary>
    /// The page engine's main process (or a page's process) busy for seconds, as happens on a slow computer or a heavy site: the
    /// window must go on answering (switching tabs, typing, moving and sizing the window, a new tab). The test's own engine is
    /// held still (suspended) for 3 s at a time, and let go by a thread of its own whatever happens. VIREO_STEPS=enginehang.
    /// </summary>
    private async Task RunEngineHangStepsAsync()
    {
        if (w.Watchdog is not { } dog) { Console.WriteLine("SKIP  enginehang (no watchdog)"); return; }
        Services.UiWatchdog.StacksGap = TimeSpan.FromSeconds(2); // every stall's stack, when they are asked for
        using var site = new PageSite();
        site.Html("/a.html", "<!doctype html><title>A</title><body style='height:4000px;background:#246'>a</body>");
        site.Html("/b.html", "<!doctype html><title>B</title><body style='height:4000px;background:#642'>b</body>");
        var a = await w.OpenTabAsync(site.Base + "/a.html");
        var b = await w.OpenTabAsync(site.Base + "/b.html");
        await WaitFor(() => !a.IsLoading && !b.IsLoading);
        await Task.Delay(800);

        // Held still for 3 s, let go by a thread of its own (even if the window's thread is stuck meanwhile).
        Task Hold(int pid)
        {
            var handle = OpenProcess(0x0800 /* PROCESS_SUSPEND_RESUME */, false, pid);
            if (handle == IntPtr.Zero) return Task.CompletedTask;
            NtSuspendProcess(handle);
            return Task.Run(() => { Thread.Sleep(3000); NtResumeProcess(handle); CloseHandle(handle); });
        }

        async Task While(string what, int pid, Func<Task> work)
        {
            dog.Reset();
            var held = Hold(pid);
            await Task.Delay(150);
            var clock = Stopwatch.StartNew();
            await work();
            var took = clock.ElapsedMilliseconds;
            await held;
            await Task.Delay(800);
            var worst = dog.WorstMs;
            var why = string.Join(" | ", dog.Stalls.OrderByDescending(s => s.Ms).Take(2).Select(s => $"{s.Ms:0} ms: {s.Doing}"));
            Console.WriteLine($"HANG  {what}: took {took} ms, window stuck at worst {worst:0} ms {why}");
            Check($"the window keeps answering while the engine is busy: {what}", worst < 500, $"worst {worst:0} ms {why}");
        }

        var engine = (int)a.View!.CoreWebView2.BrowserProcessId;

        // The check itself: the engine's window answers when it is free, and not while it is held still.
        var host = b.View!.Handle;
        var free = await Task.Run(() => Native.InnerWindowAnswers(host, 250));
        var still = Hold(engine);
        await Task.Delay(200);
        var stuck = await Task.Run(() => Native.InnerWindowAnswers(host, 250));
        await still;
        Check("the page engine is seen answering when free, and not while busy", free && !stuck, $"free: {free}, busy: {stuck}, inner window: {Native.InnerWindowForTest(host)}");
        await While("switching tabs", engine, async () => { await w.ActivateAsync(a); await Task.Delay(300); await w.ActivateAsync(b); await Task.Delay(300); });
        w.Address.Focus();
        await Task.Delay(300);
        await While("giving the page the keyboard", engine, async () => { w.FocusPage(b.View); await Task.Delay(600); });
        // Taking the keyboard back from a page is Windows' own doing (it tells the page's window, and waits): only measured.
        dog.Reset();
        var hold = Hold(engine);
        await Task.Delay(150);
        w.Address.Focus();
        await hold;
        await Task.Delay(500);
        Console.WriteLine($"HANG  the keyboard taken back from the page (Windows waits on the page's window): window stuck at worst {dog.WorstMs:0} ms");
        await w.ActivateAsync(a);
        await Task.Delay(2000); // settled: its page has the keyboard by now (the engine is catching up after the last hold)
        await While("closing a tab", engine, async () => { var c = await w.OpenTabAsync(site.Base + "/a.html?c", activate: false); await w.CloseTabAsync(c, remember: false); await Task.Delay(300); });
        await While("sizing the window", engine, async () => { for (var i = 0; i < 6; i++) { w.Width += i % 2 == 0 ? 40 : -40; await Task.Delay(120); } });
        await While("moving the window", engine, async () => { for (var i = 0; i < 6; i++) { w.Left += i % 2 == 0 ? 30 : -30; await Task.Delay(120); } });
        await While("a new tab", engine, async () => { w.ClickNewTabForTest(); await Task.Delay(600); });
        if (w.Active is { IsStartPage: true } added) await w.CloseTabAsync(added, remember: false);

        // A page's own process held still (a page stuck in a loop): only that page waits.
        var renderer = PageProcessOf(b);
        if (renderer > 0)
        {
            await w.ActivateAsync(b);
            await While("a page stuck, switching away and back", renderer, async () => { await w.ActivateAsync(a); await Task.Delay(400); await w.ActivateAsync(b); await Task.Delay(400); });
        }
        await w.CloseTabAsync(a, remember: false);
        await w.CloseTabAsync(b, remember: false);
    }

    /// <summary>The page process of a tab (the newest renderer of the engine, right after the tab's page loaded), or 0.</summary>
    private int PageProcessOf(BrowserTab tab)
    {
        try
        {
            var env = tab.View!.CoreWebView2.Environment;
            var renderers = env.GetProcessInfos().Where(p => p.Kind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.Renderer).Select(p => p.ProcessId).ToList();
            return renderers.Select(id => { try { return (id, Process.GetProcessById(id).StartTime); } catch { return (id, DateTime.MinValue); } })
                .OrderByDescending(p => p.Item2).Select(p => p.id).FirstOrDefault();
        }
        catch { return 0; }
    }
}
