using System.Diagnostics;
using System.IO;
using System.Windows;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Switching tabs never flashes: the screen in the middle of the page is watched while tabs change (pages of plain,
    /// different colours). Every colour seen must be one page's, the other's or a blend of the two (the glide between them);
    /// anything else (an empty page's colour, the window's) is a flash. Also: fast switching ends on the last tab asked
    /// for, closing the shown tab and coming back to a sleeping one do not flash either.
    /// </summary>
    private async Task RunTabSwitchStepsAsync()
    {
        using var site = new PageSite();
        site.Html("/red.html", "<!doctype html><title>Red</title><body style='margin:0;background:#c8102e;height:3000px'></body>");
        site.Html("/blue.html", "<!doctype html><title>Blue</title><body style='margin:0;background:#1e50c8;height:3000px'></body>");
        site.Html("/red2.html", "<!doctype html><title>Red 2</title><body style='margin:0;background:#c8102e;height:3000px'></body>");
        async Task<BrowserTab> Open(string path, string title)
        {
            var t = await w.OpenTabAsync(site.Base + path);
            await WaitFor(() => !t.IsLoading && t.Title == title);
            return t;
        }
        if (Only?.Contains("tabframes") == true) await TabFramesAsync();
        var red = await Open("/red.html", "Red");
        var blue = await Open("/blue.html", "Blue");
        await Task.Delay(800);

        var flashes = 0; long slowest = 0; var seen = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            var to = i % 2 == 0 ? red : blue;
            var (odd, done) = await WatchAsync(() => w.ActivateAsync(to), to == red ? Red : Blue);
            if (odd is not null) { flashes++; seen.Add(odd); }
            slowest = Math.Max(slowest, done);
            Console.WriteLine($"INFO  switch {i + 1}: done at {done} ms{(odd is not null ? $", flash {odd}" : "")} ({MainWindow.LastSwitch})");
        }
        Check("switching tabs never flashes", flashes == 0, $"{flashes} of 8 switches showed another colour ({(seen.Count == 0 ? "none" : string.Join("; ", seen.Take(4)))}); slowest switch {slowest} ms");
        Check("a switch is done within half a second", slowest < 500, $"{slowest} ms");

        // A tab left asleep (its engine at rest) comes back without a flash.
        await w.ActivateAsync(blue);
        await Task.Delay(500);
        await w.SuspendAsync(red);
        var asleep = red.Life == TabLife.Suspended;
        var (sleepOdd, sleepDone) = await WatchAsync(() => w.ActivateAsync(red), Red);
        Check("a sleeping tab comes back without a flash", asleep && sleepOdd is null && sleepDone < 700, $"asleep {asleep}, {sleepOdd ?? "no flash"}, done at {sleepDone} ms");

        // Fast switching (keys held down, or one click after another): it ends on the last tab asked for, shown, and no
        // page is left cut out of sight.
        var red2 = await Open("/red2.html", "Red 2");
        await w.ActivateAsync(red);
        await Task.Delay(600);
        _ = w.ActivateAsync(blue);
        await Task.Delay(20);
        _ = w.ActivateAsync(red2);
        await Task.Delay(900);
        Check("fast switching ends on the last tab asked for", w.Active == red2 && red2.View?.IsVisible == true && blue.View?.IsVisible != true && red.View?.IsVisible != true
            && MainWindow.PagesHeldOut == 0, $"active {w.Active?.Title}, shown: {string.Join(",", w.AllTabs.Where(t => t.View?.IsVisible == true).Select(t => t.Title))}, held {MainWindow.PagesHeldOut}");

        // Closing the shown tab: the next one comes in without a flash, and is the active one at once (a second Ctrl+W
        // right after closes it too).
        await w.ActivateAsync(blue);
        await Task.Delay(600);
        var (closeOdd, closeDone) = await WatchAsync(async () => { await w.CloseTabAsync(blue, remember: false); }, Red);
        Check("closing the shown tab does not flash", closeOdd is null && w.Active == red2, $"{closeOdd ?? "no flash"}, done at {closeDone} ms, now {w.Active?.Title}");
        var before = w.AllTabs.Count;
        var closing = w.CloseTabAsync(red2, remember: false);
        Check("right after, the next tab is the active one", w.Active is not null && w.Active != red2 && w.AllTabs.Contains(w.Active), w.Active?.Title ?? "none");
        await closing;
        await Task.Delay(400);
        await w.CloseTabAsync(red, remember: false);
    }

    /// <summary>Pictures of the glide, frame by frame (only when asked for, VIREO_STEPS=tabframes): the page area, from the screen.</summary>
    private async Task TabFramesAsync()
    {
        var a = await w.OpenTabAsync(null);
        await WaitFor(() => !a.IsLoading);
        var b = await w.OpenTabAsync(baseUrl + "/pages/mixed.html");
        await WaitFor(() => !b.IsLoading);
        await Task.Delay(1200);
        foreach (var (to, name) in new[] { (a, "left"), (b, "right") })
        {
            var view = w.Active!.View!;
            var tl = view.PointToScreen(new Point(0, 0));
            var br = view.PointToScreen(new Point(view.ActualWidth, view.ActualHeight));
            int x = (int)tl.X, y = (int)tl.Y, wd = (int)(br.X - tl.X), ht = (int)(br.Y - tl.Y);
            if (!Native.IsOwnWindowAt(x + wd / 2, y + ht / 2)) return;
            var frames = new List<(long, System.Drawing.Bitmap)>();
            using var stop = new CancellationTokenSource();
            var clock = Stopwatch.StartNew();
            var grab = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var bmp = new System.Drawing.Bitmap(wd, ht);
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(wd, ht));
                    frames.Add((clock.ElapsedMilliseconds, bmp));
                }
            });
            await w.ActivateAsync(to);
            await Task.Delay(600);
            Console.WriteLine($"INFO  frames {name}: {MainWindow.LastSwitch}");
            stop.Cancel();
            await grab;
            Directory.CreateDirectory(Path.Combine(outDir, "tabframes"));
            foreach (var (t, bmp) in frames) { bmp.Save(Path.Combine(outDir, "tabframes", $"{name}-{t:000}.png"), System.Drawing.Imaging.ImageFormat.Png); bmp.Dispose(); }
            await Task.Delay(800);
        }
        await w.CloseTabAsync(a, remember: false);
        await w.CloseTabAsync(b, remember: false);
    }

    private static readonly (int R, int G, int B) Red = (200, 16, 46), Blue = (30, 80, 200);

    /// <summary>How far a colour lies from the line between the two pages' colours (a blend of the two lies on it).</summary>
    private static double OffTheBlend((int R, int G, int B) c)
    {
        double dr = Blue.R - Red.R, dg = Blue.G - Red.G, db = Blue.B - Red.B;
        var t = Math.Clamp(((c.R - Red.R) * dr + (c.G - Red.G) * dg + (c.B - Red.B) * db) / (dr * dr + dg * dg + db * db), 0, 1);
        double x = Red.R + dr * t - c.R, y = Red.G + dg * t - c.G, z = Red.B + db * t - c.B;
        return Math.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>
    /// Does <paramref name="act"/> while the middle of the page is read from the screen as fast as it can be (only there,
    /// inside the test's own window, which is in front). Returns the first odd colour seen (null: none) and when the
    /// <paramref name="target"/> colour came to stay.
    /// </summary>
    private async Task<(string? Odd, long Done)> WatchAsync(Func<Task> act, (int R, int G, int B) target)
    {
        var view = w.Active?.View;
        if (view is null) return ("no page", 0);
        var mid = view.PointToScreen(new Point(view.ActualWidth / 2, view.ActualHeight / 2));
        var x = (int)mid.X; var y = (int)mid.Y;
        if (!Native.IsOwnWindowAt(x, y)) { Console.WriteLine("SKIP  tab switch: the page is not in front"); return (null, 0); }
        var samples = new List<(long T, (int R, int G, int B) C)>();
        using var stop = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var watcher = Task.Run(() =>
        {
            using var bmp = new System.Drawing.Bitmap(1, 1);
            using var g = System.Drawing.Graphics.FromImage(bmp);
            while (!stop.IsCancellationRequested)
            {
                try { g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(1, 1)); } catch { continue; }
                var p = bmp.GetPixel(0, 0);
                lock (samples) samples.Add((clock.ElapsedMilliseconds, (p.R, p.G, p.B)));
            }
        });
        await act();
        await Task.Delay(700);
        stop.Cancel();
        await watcher;
        var odd = samples.Where(s => OffTheBlend(s.C) > 45).ToList();
        var lastOther = samples.FindLastIndex(s => Math.Abs(s.C.R - target.R) + Math.Abs(s.C.G - target.G) + Math.Abs(s.C.B - target.B) > 24);
        var done = lastOther + 1 < samples.Count ? samples[lastOther + 1].T : clock.ElapsedMilliseconds;
        return (odd.Count == 0 ? null : $"#{odd[0].C.R:x2}{odd[0].C.G:x2}{odd[0].C.B:x2} at {odd[0].T} ms for {odd[^1].T - odd[0].T} ms", done);
    }
}
