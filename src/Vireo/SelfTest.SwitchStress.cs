using System.Diagnostics;
using System.Windows;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Switching tabs while they fall asleep and are freed (VIREO_STEPS=switchstress, and in the full run): after every switch
    /// the page of the tab asked for is the one on screen (its colour read from the screen), awake, drawing, and its scripts
    /// run. A tab put to sleep the moment it is opened (the sweep and a click at once) is the hard case.
    /// </summary>
    private async Task RunSwitchStressStepsAsync()
    {
        using var site = new PageSite();
        var colours = new List<(int R, int G, int B)>();
        for (var i = 0; i < 12; i++)
        {
            var h = i * 30.0;
            var c = HslToRgb(h, 0.65, 0.45);
            colours.Add(c);
            site.Html($"/c{i}.html", $"<!doctype html><title>Tab {i}</title><body style='margin:0;background:rgb({c.R},{c.G},{c.B});height:4000px'>" +
                "<script>window.__n=0;(function f(){window.__n++;requestAnimationFrame(f)})();</script></body>");
        }
        var tabs = new List<BrowserTab>();
        for (var i = 0; i < colours.Count; i++) tabs.Add(await w.OpenTabAsync(site.Base + $"/c{i}.html", activate: i == colours.Count - 1));
        await WaitFor(() => tabs.All(t => !t.IsLoading), 20000);
        await Task.Delay(800);

        var before = w.Suspension;
        // Tabs pause a third of a second after they are left and are freed after two and a half: every switch meets a sleeping or freed tab.
        w.Suspension = new Services.SuspensionSettings(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(2500));
        using var stop = new CancellationTokenSource();
        var sweeping = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { await w.Dispatcher.InvokeAsync(() => w.SweepNowAsync()).Task.Unwrap(); } catch { /* closing */ }
                await Task.Delay(90);
            }
        });

        var r = new Random(7);
        var wrong = new List<string>();
        var switches = 0;
        long slowest = 0;
        try
        {
            for (var i = 0; i < 60; i++)
            {
                var k = r.Next(tabs.Count);
                if (tabs[k] == w.Active) k = (k + 1) % tabs.Count;
                var to = tabs[k];
                // Half the time it is put to sleep just as it is clicked.
                if (r.Next(2) == 0) { _ = w.SuspendAsync(to); await Task.Delay(r.Next(0, 25)); }
                // Sometimes the pointer rests on it first (a freed tab starts loading out of sight).
                if (r.Next(3) == 0) { w.WarmTab(to); await Task.Delay(r.Next(20, 250)); }
                // Now and then a second click comes before the first switch is done.
                if (r.Next(5) == 0) { _ = w.ActivateAsync(tabs[(k + 3) % tabs.Count]); await Task.Delay(r.Next(5, 60)); }
                var clock = Stopwatch.StartNew();
                await w.ActivateAsync(to);
                switches++;
                var problem = await SettledOnAsync(to, colours[k], 2500);
                slowest = Math.Max(slowest, clock.ElapsedMilliseconds);
                if (problem is not null) { wrong.Add($"switch {i + 1} to {to.Title}: {problem}"); Console.WriteLine($"INFO  {wrong[^1]}"); }
                await Task.Delay(r.Next(0, 500));
            }
        }
        finally
        {
            stop.Cancel();
            await sweeping;
            w.Suspension = before;
        }
        Check("every switch shows the tab asked for, awake and drawing, even as tabs fall asleep", wrong.Count == 0,
            $"{wrong.Count} of {switches} wrong{(wrong.Count > 0 ? ": " + string.Join(" | ", wrong.Take(4)) : "")}; slowest {slowest} ms");

        // A freed tab clicked: the page left goes at once (the page area is the new tab's, loading). A freed tab with the
        // pointer resting on it: it is loading before the click.
        var shownTab = w.Active!;
        var freed = tabs.First(t => t != shownTab);
        w.Discard(freed);
        await Task.Delay(300);
        var leftView = shownTab.View;
        var switching = w.ActivateAsync(freed);
        await Task.Delay(60);
        var leftGone = leftView is null || !leftView.IsVisible;
        await switching;
        var settled = await SettledOnAsync(freed, colours[tabs.IndexOf(freed)], 4000);
        Check("a freed tab clicked: the page left goes at once, and the tab's own page comes", leftGone && settled is null, $"old page gone {leftGone}, {settled ?? "shown right"}");
        var other = tabs.First(t => t != w.Active);
        w.Discard(other);
        w.WarmTab(other);
        await Task.Delay(200);
        var warming = other.View is not null && other.View.IsVisible == false;
        await w.ActivateAsync(other);
        var warmSettled = await SettledOnAsync(other, colours[tabs.IndexOf(other)], 4000);
        Check("resting the pointer on a freed tab starts loading it out of sight; clicked, it shows", warming && warmSettled is null, $"loading before the click {warming}, {warmSettled ?? "shown right"}");
        foreach (var t in tabs.ToList()) await w.CloseTabAsync(t, remember: false);
    }

    /// <summary>Waits up to <paramref name="ms"/> for the tab's page to be right on screen; what is still wrong after that.</summary>
    private async Task<string?> SettledOnAsync(BrowserTab tab, (int R, int G, int B) colour, int ms)
    {
        var until = Environment.TickCount64 + ms;
        string? problem;
        do
        {
            await Task.Delay(150);
            problem = w.Active != tab ? $"active is {w.Active?.Title}" : await w.ShownProblemAsync();
            if (problem is null)
            {
                if (ScreenColourOf(tab) is { } seen && Far(seen, colour) > 40) problem = $"the screen shows #{seen.R:x2}{seen.G:x2}{seen.B:x2}";
                else if (await w.EvalAsync(tab, "window.__n") is { } a && int.TryParse(a, out var n1))
                {
                    await Task.Delay(120);
                    if (await w.EvalAsync(tab, "window.__n") is { } b && int.TryParse(b, out var n2) && n2 <= n1) problem = "its scripts do not run";
                }
            }
        }
        while (problem is not null && Environment.TickCount64 < until);
        return problem;
    }

    /// <summary>The colour in the middle of the tab's page, read from the screen (null when Vireo is not in front there).</summary>
    private static (int R, int G, int B)? ScreenColourOf(BrowserTab tab)
    {
        if (tab.View is not { } view) return null;
        var mid = view.PointToScreen(new Point(view.ActualWidth / 2, view.ActualHeight / 2));
        if (!Native.IsOwnWindowAt((int)mid.X, (int)mid.Y)) return null;
        using var bmp = new System.Drawing.Bitmap(1, 1);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        try { g.CopyFromScreen((int)mid.X, (int)mid.Y, 0, 0, new System.Drawing.Size(1, 1)); } catch { return null; }
        var p = bmp.GetPixel(0, 0);
        return (p.R, p.G, p.B);
    }

    private static int Far((int R, int G, int B) a, (int R, int G, int B) b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static (int R, int G, int B) HslToRgb(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return ((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
    }
}
