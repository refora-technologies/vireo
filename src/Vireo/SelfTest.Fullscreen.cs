using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out FsRect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref FsMonitorInfo info);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] private struct FsRect { public int Left, Top, Right, Bottom; public override string ToString() => $"{Left},{Top} {Right - Left}x{Bottom - Top}"; }
    [StructLayout(LayoutKind.Sequential)] private struct FsMonitorInfo { public int cbSize; public FsRect rcMonitor, rcWork; public uint dwFlags; }

    private static FsRect WindowRectOf(IntPtr hwnd) { GetWindowRect(hwnd, out var r); return r; }
    private static FsRect MonitorRectOf(IntPtr hwnd)
    {
        var info = new FsMonitorInfo { cbSize = Marshal.SizeOf<FsMonitorInfo>() };
        GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */), ref info);
        return info.rcMonitor;
    }

    /// <summary>
    /// Full screen, browser and app windows alike: F11 covers the whole monitor (the taskbar too) with the page; the bar comes
    /// down at the top edge with the window's buttons working; F11 again returns to exactly where it was (normal or maximized).
    /// A page's own full screen (a video) shows the way out, ends with Esc, and ends when another tab is chosen.
    /// </summary>
    private async Task RunFullscreenStepsAsync()
    {
        using var site = new PageSite()
            .Html("/fs.html", "<!doctype html><title>Full</title><body style='margin:0;background:#123'><div id='v' style='width:320px;height:180px;background:#c33'>video</div></body>")
            .Html("/fsapp/", "<!doctype html><title>Full app</title><body style='margin:0;background:#231'>app</body>");
        var tab = await w.OpenTabAsync(site.Base + "/fs.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "Full");
        await FullscreenRoundsAsync(w, "browser");

        // A page's own full screen.
        var before = WindowRectOf(w.Handle);
        await tab.View!.CoreWebView2!.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            "{\"expression\":\"document.getElementById('v').requestFullscreen()\",\"userGesture\":true,\"awaitPromise\":true}");
        await WaitFor(() => w.PageFullscreenForTest, 3000);
        await Task.Delay(600);
        var mon = MonitorRectOf(w.Handle);
        var rect = WindowRectOf(w.Handle);
        Check("a video's full screen covers the whole monitor", w.PageFullscreenForTest && rect.ToString() == mon.ToString(), $"{rect} on {mon}");
        var pill = await w.ShellQueryAsync<bool>("!document.getElementById('exit-full').hidden");
        await Shot("fs-page-pill");
        Check("and says how to leave it (the pill at the top)", pill);
        w.HandleShortcut(Key.Escape, ModifierKeys.None);
        await WaitFor(() => !w.PageFullscreenForTest && !w.FullscreenForTest, 3000);
        await Task.Delay(500);
        var gone = await EvalBoolAsync(tab, "document.fullscreenElement === null");
        Check("Esc ends it, in the page too", !w.FullscreenForTest && gone, $"page left: {gone}");
        Check("and the window is back where it was", WindowRectOf(w.Handle).ToString() == before.ToString(), $"{WindowRectOf(w.Handle)} (was {before})");

        // Another tab ends a page's full screen.
        var other = await w.OpenTabAsync(site.Base + "/fs.html", activate: false);
        await WaitFor(() => !other.IsLoading);
        await tab.View!.CoreWebView2!.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            "{\"expression\":\"document.getElementById('v').requestFullscreen()\",\"userGesture\":true,\"awaitPromise\":true}");
        await WaitFor(() => w.PageFullscreenForTest, 3000);
        await w.ActivateAsync(other);
        await WaitFor(() => !w.FullscreenForTest, 3000);
        Check("choosing another tab ends a page's full screen", !w.FullscreenForTest);
        await w.CloseTabAsync(other);

        // An installed app's window, the same.
        var app = new WebApp("fsapp", "Full App", site.Base + "/fsapp/");
        var win = await MainWindow.OpenAppAsync(app);
        await win.Ready;
        await WaitFor(() => win.Active is { IsLoading: false });
        await FullscreenRoundsAsync(win, "app");
        win.Close();
        await Task.Delay(500);
    }

    private async Task<bool> EvalBoolAsync(Models.BrowserTab tab, string script) => (await w.EvalAsync(tab, script)) == "true";

    /// <summary>F11 in and out, from a normal window and from a maximized one; the bar at the top edge and its buttons.</summary>
    private async Task FullscreenRoundsAsync(MainWindow win, string kind)
    {
        foreach (var maximized in new[] { false, true })
        {
            win.WindowState = maximized ? WindowState.Maximized : WindowState.Normal;
            await Task.Delay(600);
            var was = WindowRectOf(win.Handle);
            var how = maximized ? "maximized" : "normal";
            win.HandleShortcut(Key.F11, ModifierKeys.None);
            await WaitFor(() => win.FullscreenForTest, 2000);
            await Task.Delay(700);
            var mon = MonitorRectOf(win.Handle);
            var rect = WindowRectOf(win.Handle);
            Check($"{kind}, {how}: F11 covers the whole monitor, taskbar included", rect.ToString() == mon.ToString(), $"{rect} on {mon}");
            var page = win.PageScreenRect();
            Check($"{kind}, {how}: the page has all of it", Math.Abs(page.Height * win.Scale - (mon.Bottom - mon.Top)) < 2 && Math.Abs(page.Width * win.Scale - (mon.Right - mon.Left)) < 2,
                $"page {page.Width * win.Scale:0}x{page.Height * win.Scale:0}");
            if (!maximized)
            {
                // The bar comes down over the page at the top edge, with the window's buttons on it.
                win.RevealBarForTest(true);
                await Task.Delay(700);
                var close = await win.ShellQueryAsync<double[]>("(() => { const r = document.getElementById('close').getBoundingClientRect(); return [r.top, r.bottom, r.width]; })()") ?? [0, 0, 0];
                await Shot($"fs-{kind}-bar");
                Check($"{kind}: at the top edge the bar comes down, Close on it", close[2] > 0 && close[0] >= -0.5 && close[1] > 10, string.Join(",", close.Select(v => v.ToString("0"))));
                await win.ShellQueryAsync<object>("document.getElementById('min').click()");
                await WaitFor(() => win.WindowState == WindowState.Minimized, 2000);
                Check($"{kind}: its Minimize works in full screen", win.WindowState == WindowState.Minimized);
                win.UnminimizeAsItWas();
                await Task.Delay(800);
                Check($"{kind}: and it comes back in full screen", win.FullscreenForTest && WindowRectOf(win.Handle).ToString() == MonitorRectOf(win.Handle).ToString(), WindowRectOf(win.Handle).ToString());
                win.RevealBarForTest(false);
                await Task.Delay(400);
            }
            win.HandleShortcut(Key.F11, ModifierKeys.None);
            await WaitFor(() => !win.FullscreenForTest, 2000);
            await Task.Delay(700);
            var back = WindowRectOf(win.Handle);
            Check($"{kind}, {how}: F11 again returns exactly", back.ToString() == was.ToString() && IsZoomed(win.Handle) == maximized, $"{back} (was {was}), maximized {IsZoomed(win.Handle)}");
        }
        win.WindowState = WindowState.Normal;
        await Task.Delay(400);
    }
}
