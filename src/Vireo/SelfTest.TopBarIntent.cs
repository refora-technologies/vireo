using System.Diagnostics;
using System.Runtime.InteropServices;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    // INPUT for the mouse on 64-bit Windows (40 bytes): the type, then dx, dy, data, flags, time, extra from byte 8.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct MouseInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int Dx;
        [FieldOffset(12)] public int Dy;
        [FieldOffset(16)] public uint Data;
        [FieldOffset(20)] public uint Flags;
        [FieldOffset(24)] public uint Time;
        [FieldOffset(32)] public IntPtr Extra;
    }

    [DllImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)]
    private static extern uint SendMouse(uint count, MouseInput[] inputs, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    /// <summary>Moves the real pointer through Windows' input (as a mouse does), so it is in Windows' own move history.</summary>
    private static void PointerTo(double x, double y)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77), width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        var input = new MouseInput
        {
            Type = 0,
            Dx = (int)Math.Round((x - left) * 65535.0 / (width - 1)),
            Dy = (int)Math.Round((y - top) * 65535.0 / (height - 1)),
            Flags = 0x0001 | 0x8000 | 0x4000, // move, absolute, the whole desktop
        };
        SendMouse(1, [input], Marshal.SizeOf<MouseInput>());
    }

    /// <summary>A hand's move (minimum-jerk, the shape real pointer moves follow) from one place to another over ms, a step
    /// every 4 ms, off the window's thread so the window watches it as it would a person's.</summary>
    private static Task HandMove(double x0, double y0, double x1, double y1, double ms) => Task.Run(() =>
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var u = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms);
            var k = 10 * Math.Pow(u, 3) - 15 * Math.Pow(u, 4) + 6 * Math.Pow(u, 5);
            PointerTo(x0 + (x1 - x0) * k, y0 + (y1 - y0) * k);
            if (u >= 1) return;
            var next = clock.Elapsed.TotalMilliseconds + 4;
            while (clock.Elapsed.TotalMilliseconds < next) Thread.SpinWait(50);
        }
    });

    /// <summary>
    /// The hidden top bar of an app window, with the real pointer, on a page laid out like a video site's top (a search box
    /// 12 px down, its avatar 16 px down): moves to them never bring the bar, even very fast ones; moving up into the free
    /// space above them brings it at once; heading down into the page folds it at once, drifting off it soon after.
    /// </summary>
    private async Task RunTopBarIntentStepsAsync()
    {
        using var site = new PageSite().Html("/intentapp/",
            "<!doctype html><title>Intent app</title><body style='margin:0;background:#0f0f0f;font:16px Segoe UI;color:#ddd'>" +
            "<div style='position:relative;height:64px'>" +
            "<input placeholder=Search style='position:absolute;left:160px;top:12px;width:400px;height:40px;box-sizing:border-box;border-radius:20px;border:1px solid #333;background:#121212;color:#ddd;padding:0 16px'>" +
            "<button onclick=\"document.title='avatar clicked'\" style='position:absolute;left:600px;top:16px;width:32px;height:32px;border-radius:50%;border:0;background:#63d'>F</button></div>" +
            "<div style='height:3000px'></div></body>");
        var app = new WebApp("intentapp", "Intent App", site.Base + "/intentapp/");
        var win = await MainWindow.OpenAppAsync(app);
        await win.Ready;
        var tab = win.Active!;
        await WaitFor(() => !tab.IsLoading && tab.Title == "Intent app");
        var before = win.Settings.HideTopBarInApps;
        win.Settings.HideTopBarInApps = true;
        MainWindow.ApplyBarModeEverywhere();
        // Used on its own, as an installed app is: the browser window from the other steps is put away, the app in front.
        var browserWas = w.WindowState;
        w.WindowState = System.Windows.WindowState.Minimized;
        await Task.Delay(300);
        // Maximized, as installed apps mostly are: the window's top is the screen's top, which stops the pointer.
        var appWas = win.WindowState;
        win.WindowState = System.Windows.WindowState.Maximized;
        // On top for the step: another program may be in front on this screen, and Windows does not let a test take that
        // program's place.
        win.Topmost = true;
        win.Activate();
        SetForegroundWindow(win.Handle);
        win.RevealBarForTest(false);
        await Task.Delay(1500);
        {
            var (cx, cy) = win.PageOriginForTest();
            var at = Host.Win32.WindowFromPoint(new Host.Win32.POINT(cx + 300, cy + 20));
            Check("the app window is on top, nothing over it", Host.Win32.GetAncestor(at, 2) == win.Handle, "");
        }
        Host.Win32.GetCursorPos(out var was);
        try
        {
            var s = win.ScaleForTest;
            var (px, py) = win.PageOriginForTest();
            double X(double css) => px + css * s;
            double Y(double css) => py + css * s;
            var searchX = X(360);

            async Task Reset()
            {
                win.RevealBarForTest(false);
                PointerTo(searchX, Y(400));
                await Task.Delay(500);
                // Near the top for a moment first (the page's free space is measured then), and back down to start.
                PointerTo(searchX, Y(100));
                await Task.Delay(250);
                PointerTo(searchX, Y(400));
                await Task.Delay(120);
            }

            // When the bar was wanted, in ms from the end of the move (negative: before it ended; null: not within the time given).
            async Task<double?> WantedAfter(Task move, double within)
            {
                var clock = Stopwatch.StartNew();
                double? ended = null, wanted = null;
                while (true)
                {
                    var now = clock.Elapsed.TotalMilliseconds;
                    if (ended is null && move.IsCompleted) ended = now;
                    if (wanted is null && win.BarWantedForTest) wanted = now;
                    if (ended is not null && (wanted is not null || now - ended > within)) break;
                    await Task.Delay(1);
                }
                await move;
                return wanted - ended;
            }

            var wrong = new List<string>();
            foreach (var (name, toX, toY, ms) in new[]
            {
                ("the search box", 360.0, 32.0, 300.0), ("the search box, very fast", 360.0, 32.0, 160.0),
                ("the avatar", 616.0, 30.0, 250.0), ("the avatar, very fast", 616.0, 26.0, 160.0),
            })
            {
                await Reset();
                if (await WantedAfter(HandMove(searchX, Y(400), X(toX), Y(toY), ms), 400) is not null) wrong.Add($"{name} ({win.RevealedForTest})");
            }
            Check("moves to a page's own top buttons never bring the bar, however fast", wrong.Count == 0, wrong.Count == 0 ? "" : "came for " + string.Join(", ", wrong));

            var late = new List<double?>();
            var notes = new List<string>();
            for (var i = 0; i < 3; i++)
            {
                await Reset();
                late.Add(await WantedAfter(HandMove(searchX, Y(400), searchX, Y(5), 350), 300));
                notes.Add(win.IntentForTest);
            }
            Check("moving up into the free space above the search box brings it at once", late.All(l => l is not null && l <= 90),
                string.Join(" ", late.Select(l => l is null ? "never" : $"{l:0} ms")) + "; " + notes[^1]);

            // Thrown at the top (aimed 40 px past it; the screen's edge stops it): timed from when it gets there.
            await Reset();
            {
                double from = 400, to = -40, ms = 220, lo = 0, hi = 1;
                for (var i = 0; i < 40; i++) { var m = (lo + hi) / 2; var k = 10 * Math.Pow(m, 3) - 15 * Math.Pow(m, 4) + 6 * Math.Pow(m, 5); if (from + (to - from) * k > 0) lo = m; else hi = m; }
                var crosses = lo * ms;
                var clock0 = Stopwatch.StartNew();
                var move = HandMove(searchX, Y(from), X(300), Y(to), ms);
                double? wantedAt = null;
                while (clock0.Elapsed.TotalMilliseconds < ms + 200) { if (win.BarWantedForTest) { wantedAt = clock0.Elapsed.TotalMilliseconds; break; } await Task.Delay(1); }
                await move;
                Check("thrown at the top it comes on contact", wantedAt is not null && wantedAt - crosses <= 35,
                    (wantedAt is null ? "never" : $"{wantedAt - crosses:0} ms from crossing the top") + "; " + win.IntentForTest);
            }

            // Folding: heading down into the page.
            await Reset();
            await HandMove(searchX, Y(400), searchX, Y(5), 350);
            await WaitFor(() => win.BarWantedForTest, 1000);
            await Task.Delay(400);
            var (_, barBottom) = win.BarEdgesForTest();
            var clock = Stopwatch.StartNew();
            await HandMove(searchX, Y(5), searchX, barBottom + 300 * s, 220);
            var foldAt = -1.0;
            while (clock.Elapsed.TotalMilliseconds < 1200) { if (!win.BarWantedForTest) { foldAt = clock.Elapsed.TotalMilliseconds; break; } await Task.Delay(2); }
            Check("heading down into the page folds it by the end of the move", foldAt >= 0 && foldAt <= 260, foldAt < 0 ? "never" : $"{foldAt:0} ms after the move began (220 ms move)");

            // Drifting slowly off the bar: a short grace, then it folds.
            await Reset();
            await HandMove(searchX, Y(400), searchX, Y(5), 350);
            await WaitFor(() => win.BarWantedForTest, 1000);
            await Task.Delay(400);
            (_, barBottom) = win.BarEdgesForTest();
            await HandMove(searchX, Y(5), searchX, barBottom + 40 * s, 900);
            clock.Restart();
            foldAt = -1;
            while (clock.Elapsed.TotalMilliseconds < 1500) { if (!win.BarWantedForTest) { foldAt = clock.Elapsed.TotalMilliseconds; break; } await Task.Delay(2); }
            Check("drifting off it, it folds soon after", foldAt >= 0 && foldAt <= 320, foldAt < 0 ? "never" : $"{foldAt:0} ms after");
            // The bar down, the page stands lower whole: a click on its avatar, where it now is, reaches it.
            await Reset();
            win.RevealBarForTest(true);
            await Task.Delay(600);
            var (_, pushedTo) = win.BarEdgesForTest();
            PointerTo(X(616), pushedTo + 32 * s);
            await Task.Delay(150);
            SendMouse(2, [new MouseInput { Type = 0, Flags = 0x0002 }, new MouseInput { Type = 0, Flags = 0x0004 }], Marshal.SizeOf<MouseInput>());
            await WaitFor(() => tab.Title == "avatar clicked", 2000);
            Check("with the page pushed down, a click lands where the page now is", tab.Title == "avatar clicked", tab.Title);
            win.RevealBarForTest(false);

            // The bar the interface shows, not only what the window asked for: once the window asks it up, it goes up there too
            // (a refusal there kept it down over a page whose bottom it pushed off the window).
            async Task<bool> ShownInInterface() => await win.ShellQueryAsync<bool>("document.documentElement.classList.contains('bar-shown')");
            async Task<double> FoldsInInterfaceWithin(int ms)
            {
                var c = Stopwatch.StartNew();
                while (c.Elapsed.TotalMilliseconds < ms) { if (!await ShownInInterface()) return c.Elapsed.TotalMilliseconds; await Task.Delay(20); }
                return -1;
            }
            async Task ClickPageAt(double x, double y)
            {
                PointerTo(x, y);
                await Task.Delay(120);
                SendMouse(2, [new MouseInput { Type = 0, Flags = 0x0002 }, new MouseInput { Type = 0, Flags = 0x0004 }], Marshal.SizeOf<MouseInput>());
            }
            // After the address box was used: a click in the page, then the pointer off the bar.
            await Reset();
            win.FocusAddressForTest();
            await Task.Delay(500);
            await ClickPageAt(searchX, Y(600));
            await Task.Delay(400);
            win.RevealBarForTest(false);
            var afterAddress = await FoldsInInterfaceWithin(1500);
            Check("after the address box was used and the page clicked, the bar folds away in the interface too", afterAddress >= 0,
                afterAddress < 0 ? $"still shown (window wants it: {win.BarWantedForTest})" : $"{afterAddress:0} ms");
            // The address box asked for, and the page taking the keyboard at once (a page that takes it as it loads).
            await Reset();
            win.FocusAddressForTest();
            await Task.Delay(60);
            await ClickPageAt(searchX, Y(600));
            await Task.Delay(900);
            win.RevealBarForTest(false);
            var quick = await FoldsInInterfaceWithin(1500);
            Check("the address box asked for and the page taking the keyboard at once: the bar still folds away", quick >= 0 && !win.Address.IsKeyboardFocused,
                quick < 0 ? $"still shown (address counted as in use: {win.Address.IsKeyboardFocused})" : $"{quick:0} ms, address in use {win.Address.IsKeyboardFocused}");
            // The pointer on a toolbar button, up onto the top strip, then straight down into the page.
            await Reset();
            await HandMove(searchX, Y(400), searchX, Y(5), 350);
            await WaitFor(() => win.BarWantedForTest, 1000);
            await Task.Delay(400);
            var (stripTop, stripBar) = win.BarEdgesForTest();
            PointerTo(searchX, stripBar - 20 * s); // on the toolbar (the address box row)
            await Task.Delay(300);
            PointerTo(searchX, stripTop + 4 * s); // the top strip (drags the window)
            await Task.Delay(300);
            await HandMove(searchX, stripTop + 4 * s, searchX, Y(500), 250);
            var afterStrip = await FoldsInInterfaceWithin(1500);
            Check("from the bar's top strip straight into the page, the bar folds away in the interface too", afterStrip >= 0,
                afterStrip < 0 ? $"still shown (window wants it: {win.BarWantedForTest})" : $"{afterStrip:0} ms");
            win.RevealBarForTest(false);

            // Resting at the very top (the edge, then the bar's top strip, which drags the window): it comes once and stays.
            async Task<(int Flips, bool Shown)> Rest(double x, double y, int ms)
            {
                PointerTo(x, y);
                var flips = 0;
                var last = win.BarWantedForTest;
                var clock2 = Stopwatch.StartNew();
                while (clock2.Elapsed.TotalMilliseconds < ms)
                {
                    await Task.Delay(5);
                    var now = win.BarWantedForTest;
                    if (now != last) { flips++; last = now; }
                }
                return (flips, last);
            }
            await Reset();
            var (top, _) = win.BarEdgesForTest();
            var atEdge = await Rest(searchX, top, 2000);
            var onStrip = await Rest(searchX, top + 6 * s, 2000);
            Check("resting at the very top edge it comes once and stays", atEdge.Flips == 1 && atEdge.Shown, $"{atEdge.Flips} changes, shown at the end {atEdge.Shown}");
            Check("and on the bar's top strip it stays", onStrip.Flips == 0 && onStrip.Shown, $"{onStrip.Flips} changes");

            // A window lower on the screen: a few pixels above its top also bring the bar, and it stays while the pointer rests there.
            win.WindowState = System.Windows.WindowState.Normal;
            await Task.Delay(800);
            win.RevealBarForTest(false);
            PointerTo(searchX, Y(400));
            await Task.Delay(500);
            (top, _) = win.BarEdgesForTest();
            var screenTop = Native.ScreenOf(win.Handle)?.Bounds.Y ?? int.MinValue;
            if (top - 4 * s > screenTop)
            {
                var above = await Rest(searchX, top - 4 * s, 2000);
                Check("resting just above a window lower down it does not flicker", above.Flips <= 1, $"{above.Flips} changes, shown at the end {above.Shown}");
            }
        }
        finally
        {
            SetCursorPos(was.X, was.Y);
            win.Settings.HideTopBarInApps = before;
            MainWindow.ApplyBarModeEverywhere();
            win.Topmost = false;
            win.WindowState = appWas;
            win.Close();
            w.WindowState = browserWas;
        }
    }
}
